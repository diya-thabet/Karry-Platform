import { json, noContent, on, problem, type Route } from "../http";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const readAt = "2026-11-25T10:00:00Z";

/** The person's notifications, Web Push, the company's rules and the person's channel choices (ADR-0039). */
export function notificationsRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  const { notices, noticeRules, choices, preferences } = s;

  // The person's own notifications (ADR-0039 §3): the list with an ETag and a 304.
  const mine = on("GET", /^\/api\/v1\/notifications\/mine$/, ({ request }) => {
    const unread = notices.filter((n) => n.readAt === null).length;
    const tag = `"${notices.map((n) => `${n.id}.${n.readAt === null ? "0" : "1"}`).join(";")}|${String(unread)}"`;
    return request.headers.get("If-None-Match") === tag
      ? new Response(null, { status: 304, headers: { ETag: tag } })
      : new Response(JSON.stringify({ items: notices, unread }), { status: 200, headers: { "Content-Type": "application/json", ETag: tag } });
  });

  const readAll = on("POST", /^\/api\/v1\/notifications\/read-all$/, () => {
    const count = notices.filter((n) => n.readAt === null).length;
    notices.forEach((n, index) => { notices[index] = { ...n, readAt: n.readAt ?? readAt }; });
    return json(200, { count });
  });

  // The company's rule switches (ADR-0039 §2).
  const switchRule = on("PUT", /^\/api\/v1\/notifications\/rules\/([^/]+)$/, ({ body }, [type = ""]) => {
    const rule = noticeRules.find((r) => r.type === decodeURIComponent(type));
    if (!rule) {
      return null;
    }

    rule.enabled = (body as { enabled: boolean }).enabled;
    rule.changedAt = "2026-11-26T09:00:00Z";
    rule.changedBy = "admin-1";
    return json(200, rule);
  });

  // The person's channel choices (ADR-0039 §2).
  const choose = on("PUT", /^\/api\/v1\/notifications\/preferences\/([^/]+)\/([^/]+)$/, ({ body }, [type = "", channelName = ""]) => {
    const choice = choices[decodeURIComponent(type)];
    if (!choice) {
      return null;
    }

    const channel = decodeURIComponent(channelName);
    if (!(channel in choice)) {
      return problem(400, "notifications.channel_invalid");
    }

    choice[channel] = (body as { enabled: boolean }).enabled;
    return json(200, preferences());
  });

  const markRead = on("POST", /^\/api\/v1\/notifications\/([^/]+)\/read$/, (_, [id]) => {
    const index = notices.findIndex((n) => n.id === id);
    const found = notices[index];
    if (!found) {
      return null;
    }

    notices[index] = { ...found, readAt: found.readAt ?? readAt };
    return json(200, notices[index]);
  });

  return [
    mine, readAll,
    // Web Push (ADR-0039 §5): the key while on, and the person's browser subscriptions.
    on("*", /^\/api\/v1\/notifications\/push\/key$/, () => (options.pushKey ? json(200, { publicKey: options.pushKey }) : problem(404, "notifications.push_off"))),
    on("*", /^\/api\/v1\/notifications\/push\/subscription(\/remove)?$/, () => noContent()),
    on("GET", /^\/api\/v1\/notifications\/rules$/, () => json(200, noticeRules)),
    on("GET", /^\/api\/v1\/notifications\/preferences$/, () => json(200, preferences())),
    switchRule, choose, markRead,
    on("*", /^\/api\/v1\/notifications\/.*$/, () => problem(404, "notifications.not_found")),
  ];
}
