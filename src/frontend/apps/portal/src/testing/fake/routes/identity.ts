import type { components } from "@karry/api-client";
import type { Role, SupportSession, User } from "../types";
import { json, nextVersion, noContent, on, problem, stale, type Ctx, type Route } from "../http";
import { supportSession } from "../factories";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

/** Identity paths are matched without their `/api/v1/identity` prefix (`ctx.path`). */
const id = (path: string) => new RegExp(`^\\/api\\/v1\\/identity${path}$`);

const permissions = {
  permissions: [
    { code: "identity.users.read", module: "identity", scope: "site", privileged: false },
    { code: "identity.users.manage", module: "identity", scope: "site", privileged: true },
    { code: "identity.roles.read", module: "identity", scope: "tenant", privileged: false },
    { code: "identity.roles.manage", module: "identity", scope: "tenant", privileged: true },
    { code: "audit.ledger.read", module: "audit", scope: "site", privileged: false },
    { code: "audit.ledger.verify", module: "audit", scope: "site", privileged: false },
  ],
  sensitiveFields: [{ code: "probe.quote.unit-price", module: "probe", fallback: "masked" }],
};

const consentCode = "4HQX-2M7D-9RKA-TP3B";

/** The person's access, the permissions and the roles. */
function roleRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  const { roles } = s;
  const create = on("POST", id("/roles"), ({ body }) => {
    const draft = body as components["schemas"]["CreateRole"];
    const created: Role = {
      code: "custom-0001", isDefault: false, name: draft.name, description: draft.description, basedOn: draft.basedOn, office: draft.office ?? true,
      privileged: false, permissions: draft.permissions ?? [], fieldLevels: draft.fieldLevels ?? {}, version: '"1"',
    };
    roles.push(created);
    return json(201, created);
  });

  const change = on("*", id("/roles/([^/]+)(?:/field-levels)?"), ({ method, body, ifMatch }, [code]) => {
    const index = roles.findIndex((r) => r.code === code);
    const role = roles[index];
    if (!role) {
      return problem(404, "identity.role_not_found");
    }

    if (method === "GET") {
      return json(200, role);
    }

    if (stale(ifMatch, role)) {
      return problem(409, "request.version_conflict");
    }

    if (method === "DELETE") {
      roles.splice(index, 1);
      return noContent();
    }

    return json(200, (roles[index] = { ...role, ...(body as object), version: nextVersion(role.version) }));
  });

  return [
    on("GET", id("/me/field-account"), () => json(200, options.fieldAccount ?? { linked: true, unlinkedNamesake: false })),
    on("GET", id("/me/access"), () => json(200, { permissions: options.permissions })),
    on("GET", id("/permissions"), () => json(200, permissions)),
    on("GET", id("/roles"), () => json(200, { items: roles })),
    create, change,
  ];
}

/** Office users: their roles, the link to their field account and their PIN. */
function userRoutes(s: FakeState): Route[] {
  const { users } = s;
  /** Calls `then` with the user's index and record, or answers 404. */
  const withUser = (userId: string | undefined, then: (index: number, found: User) => Response) => {
    const index = users.findIndex((u) => u.id === userId);
    const found = users[index];
    return found ? then(index, found) : problem(404, "identity.user_not_found");
  };

  const roles = on("PUT", id("/users/([^/]+)/roles"), ({ body, ifMatch }, [userId]) => withUser(userId, (index, found) => (stale(ifMatch, found)
    ? problem(409, "request.version_conflict")
    : json(200, (users[index] = { ...found, roles: (body as { roles: User["roles"] }).roles, version: nextVersion(found.version) })))));

  // An office account's link to the same person's field account (ADR-0037 §4): one office account per field account.
  const fieldAccount = on("PUT", id("/users/([^/]+)/field-account"), ({ body }, [userId]) => withUser(userId, (index, found) => {
    const fieldUserId = (body as { fieldUserId: string | null }).fieldUserId;
    if (linkedElsewhere(users, found, fieldUserId)) {
      return problem(409, "identity.field_account_linked");
    }

    users[index] = { ...found, linkedFieldUserId: fieldUserId };
    return noContent();
  }));

  const pin = on("PUT", id("/users/([^/]+)/pin"), ({ body }, [userId]) => withUser(userId, (index, found) => {
    if (/^(\d)\1+$/.test((body as { pin: string }).pin)) {
      return problem(400, "identity.pin_too_simple");
    }

    users[index] = { ...found, pinSet: true };
    return noContent();
  }));

  return [
    on("GET", id("/users"), () => json(200, { items: users, nextCursor: null })),
    on("GET", id("/users/([^/]+)"), (_, [userId]) => withUser(userId, (_index, found) => json(200, found))),
    roles, fieldAccount, pin,
  ];
}

/** Another office account is already linked to this field account (ADR-0037 §4: one office account per field account). */
const linkedElsewhere = (users: User[], found: User, fieldUserId: string | null) =>
  fieldUserId !== null && fieldUserId !== "" && users.some((u) => u.id !== found.id && u.linkedFieldUserId === fieldUserId);

/** Ends a running session; 404 for an unknown one, 422 for one already ended. */
function endSession(sessions: SupportSession[], sessionId: string | undefined, endedAt: string): Response {
  const index = sessions.findIndex((x) => x.id === sessionId);
  const found = sessions[index];
  if (!found?.active) {
    return found ? problem(422, "support.session_ended") : problem(404, "support.session_not_found");
  }

  sessions[index] = { ...found, active: false, endedAt };
  return json(200, sessions[index]);
}

/** Why an operator may not open a session: a wrong consent code, or break-glass without a reason of 30 characters or more. */
function refusal(input: { code: string | null; reason: string | null }): Response | null {
  if (input.code !== null && input.code !== consentCode) {
    return problem(422, "support.consent_invalid");
  }

  return input.code === null && (input.reason ?? "").trim().length < 30 ? problem(400, "support.reason_required") : null;
}

/** A session the operator opens with a company: with its consent code, or break-glass with a reason. */
function openSession(sessions: SupportSession[], { body }: Ctx, [tenantId = ""]: string[]): Response {
  const input = body as { code: string | null; reason: string | null };
  const refused = refusal(input);
  if (refused) {
    return refused;
  }

  const breakGlass = input.code === null;
  const opened: SupportSession = supportSession({
    id: `0192f0c1-0000-7000-8000-00000000d${String(sessions.length + 101)}`, tenantId, mode: breakGlass ? "break_glass" : "consent",
    operatorName: "Ops Karry", reason: breakGlass ? input.reason : null, startedAt: new Date().toISOString(), endsAt: new Date(Date.now() + 60 * 60_000).toISOString(),
  });
  sessions.unshift(opened);
  return json(201, opened);
}

/** Support sessions (ADR-0029): the company's consent code, its sessions, and the operator's sessions with a company. */
function supportRoutes(s: FakeState): Route[] {
  const { supportSessions } = s;
  return [
    on("POST", id("/support/consents"), () => json(201, { consentId: "0192f0c1-0000-7000-8000-00000000c001", code: consentCode, expiresAt: new Date(Date.now() + 30 * 60_000).toISOString() })),
    on("GET", id("/support/sessions"), () => json(200, { items: supportSessions })),
    on("POST", id("/support/sessions/([^/]+)/end"), (_, [sessionId]) => endSession(supportSessions, sessionId, "2026-10-29T10:20:00Z")),
    on("GET", id("/tenants/([^/]+)/support-sessions"), (_, [tenantId]) => json(200, { items: supportSessions.filter((x) => x.tenantId === tenantId) })),
    on("POST", id("/tenants/([^/]+)/support-sessions"), (ctx, params) => openSession(supportSessions, ctx, params)),
    on("POST", id("/tenants/[^/]+/support-sessions/([^/]+)/end"), (_, [sessionId]) => endSession(supportSessions, sessionId, new Date().toISOString())),
  ];
}

/** The company's tablets: the list, an enrolment code for a site, and revoking one. */
function deviceRoutes(s: FakeState): Route[] {
  const { devices, sites } = s;
  const enroll = on("POST", id("/devices/enrollments"), ({ body }) => {
    const { siteId, role = "field" } = body as { siteId: string; role?: string };
    if (!sites.some((site) => site.id === siteId)) {
      return problem(400, "devices.site_invalid");
    }
    if (!["field", "weighbridge", "store"].includes(role)) {
      return problem(400, "devices.role_invalid");
    }

    return json(201, {
      enrollmentId: "0192f0c1-0000-7000-8000-00000000e001", siteId, role, code: "7KQ2-M9XD-4RTA-0PZB",
      url: `https://${s.tenant.slug}.field.karry.test/enroll#7KQ2-M9XD-4RTA-0PZB`, expiresAt: new Date(Date.now() + 15 * 60_000).toISOString(),
    });
  });

  const revoke = on("POST", id("/devices/([^/]+)/revoke"), (_, [deviceId]) => {
    const index = devices.findIndex((d) => d.id === deviceId);
    const found = devices[index];
    if (!found) {
      return problem(404, "devices.not_found");
    }

    devices[index] = { ...found, status: "revoked", revokedAt: "2026-10-28T10:00:00Z" };
    return json(200, devices[index]);
  });

  return [on("GET", id("/devices"), () => json(200, devices)), enroll, revoke];
}

/** Identity: access, roles, users, support sessions and tablets. */
export function identityRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  return [...roleRoutes(s, options), ...userRoutes(s), ...supportRoutes(s), ...deviceRoutes(s)];
}
