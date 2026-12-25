import type { HaulerInput, NumberingSettings, Truck, TruckInput } from "../types";
import { file, json, matches, on, problem, query, stale, testId, versioned, type Route } from "../http";
import { hauler, nextVersion, truck } from "../factories";
import type { FakeState } from "../state";

const base = "^\\/api\\/v1\\/weighbridge";
const haulersPath = new RegExp(`${base}\\/haulers$`);
const trucksPath = new RegExp(`${base}\\/trucks(\\/unknown)?$`);

/** A plate or a name as the API compares them: letters and digits only, upper case. */
const key = (text: string) => text.toUpperCase().replace(/[^A-Z0-9]/g, "");

/** Another hauler of the company has this name, however it is written. */
const nameTaken = (s: FakeState, name: string | null | undefined, except: string) => s.haulers.some((h) => h.id !== except && key(h.name) === key(name ?? ""));

/** A truck's details as the API takes them (tare, payload, axles, hauler). */
function truckDetails(input: TruckInput): Partial<Truck> {
  const tare = input.tare?.kg && input.tare.on ? { kg: Number(input.tare.kg), on: input.tare.on, method: input.tare.method ?? "weighed" } : null;
  const maxPayloadKg = input.maxPayloadKg === null ? null : Number(input.maxPayloadKg);
  return { haulerId: input.haulerId ?? null, tare, maxPayloadKg, axles: input.axles ?? null };
}

/** What a verify, archive or restore makes of the truck's status. */
const statusAfter = (action: string, status: string) => {
  if (action === "verify") return status === "unverified" ? "active" : status;
  return action === "archive" ? "archived" : "active";
};

const listHaulers = (s: FakeState) => on("GET", haulersPath, ({ url }) => {
  const all = url.searchParams.get("includeArchived") === "true";
  return json(200, { items: s.haulers.filter((h) => all || h.status === "active") });
});

const createHauler = (s: FakeState) => on("POST", haulersPath, ({ body }) => {
  const input = body as HaulerInput;
  return nameTaken(s, input.name, "")
    ? problem(409, "weighbridge.hauler_name_taken")
    : versioned(s.haulers, "").add(hauler({ id: testId(9500, s.haulers.length + 1), name: input.name ?? "", phone: input.phone ?? null }));
});

const changeHauler = (s: FakeState) => on("PUT", new RegExp(`${base}\\/haulers\\/([^/]+)$`), ({ body }, [id = ""]) => {
  const input = body as HaulerInput;
  if (nameTaken(s, input.name, id)) {
    return problem(409, "weighbridge.hauler_name_taken");
  }

  const changed = { name: input.name ?? "", phone: input.phone ?? null, status: input.status ?? "active" };
  return versioned(s.haulers, "weighbridge.hauler_not_found").with(id, (found, save) => save({ ...found, ...changed }));
});

/** Trucks by any part of the plate (spaces, dashes and case ignored) and status. */
const searchTrucks = (s: FakeState) => on("GET", trucksPath, ({ url }) => {
  const plate = key(url.searchParams.get("plate") ?? "");
  const status = query(url, "status");
  return json(200, { items: s.trucks.filter((t) => matches(status, t.status) && t.plateKey.includes(plate)) });
});

/** A registered truck, or an unknown one met at the desk (unverified). */
const createTruck = (s: FakeState) => on("POST", trucksPath, ({ body }, [unknown]) => {
  const input = body as TruckInput;
  const plate = (input.plate ?? "").trim().toUpperCase();
  if (key(plate).length < 2) {
    return problem(400, "weighbridge.truck_plate_invalid");
  }

  if (s.trucks.some((t) => t.plateKey === key(plate))) {
    return problem(409, "weighbridge.truck_plate_taken");
  }

  const status = unknown ? "unverified" : "active";
  return versioned(s.trucks, "").add(truck({ ...truckDetails(input), id: testId(9600, s.trucks.length + 1), plate, plateKey: key(plate), status }));
});

const truckRoute = (s: FakeState) => on("*", new RegExp(`${base}\\/trucks\\/([^/]+)$`), ({ method, body, ifMatch }, [id = ""]) =>
  versioned(s.trucks, "weighbridge.truck_not_found").with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found) ? problem(409, "request.version_conflict") : save({ ...found, ...truckDetails(body as TruckInput) });
  }));

const transition = (s: FakeState) => on("POST", new RegExp(`${base}\\/trucks\\/([^/]+)\\/(verify|archive|restore)$`), (_, [id = "", action = ""]) =>
  versioned(s.trucks, "weighbridge.truck_not_found").with(id, (found, save) => {
    const status = statusAfter(action, found.status);
    return status === found.status ? json(200, found) : save({ ...found, status });
  }));

/** A change of the company's numbering on the version the form was filled from (If-Match, H-C1). */
const changeNumbering = (s: FakeState, change: (body: unknown) => Partial<NumberingSettings> | null) => ({ body, ifMatch }: { body: unknown; ifMatch: string | null }) => {
  if (stale(ifMatch, s.numbering)) {
    return problem(409, "request.version_conflict");
  }

  const changed = change(body);
  if (changed === null) {
    return problem(400, "weighbridge.numbering_policy_invalid");
  }

  s.numbering = { ...s.numbering, ...changed, version: nextVersion(s.numbering.version) };
  return json(200, s.numbering);
};

const policies = ["online_only", "provisional_allowed"];

/** The company's ticket numbering (ADR-0043): its policy, the stored tare, the blocks and voiding what one has left. */
function numberingRoutes(s: FakeState): Route[] {
  return [
    on("GET", new RegExp(`${base}/numbering$`), () => json(200, s.numbering)),
    on("PUT", new RegExp(`${base}/numbering$`), changeNumbering(s, (body) => {
      const { policy } = body as { policy: string | null };
      return policy !== null && policies.includes(policy) ? { policy } : null;
    })),
    on("PUT", new RegExp(`${base}/numbering/stored-tare$`), changeNumbering(s, (body) => {
      const { allowed } = body as { allowed: boolean | null };
      return allowed === null ? null : { storedTareAllowed: allowed };
    })),
    on("GET", new RegExp(`${base}/number-blocks$`), ({ url }) => {
      const all = url.searchParams.get("includeClosed") === "true";
      return json(200, { items: s.numberBlocks.filter((b) => all || b.status === "open") });
    }),
    voidBlock(s),
  ];
}

/** Voids what a block has left: refused without a reason or once the block is closed. */
const voidBlock = (s: FakeState) => on("POST", new RegExp(`${base}/number-blocks/([^/]+)/void$`), ({ body }, [id = ""]) => {
  const index = s.numberBlocks.findIndex((b) => b.id === id);
  const found = s.numberBlocks[index];
  if (!found) {
    return problem(404, "weighbridge.block_not_found");
  }

  const reason = ((body as { reason: string | null }).reason ?? "").trim();
  if (found.status !== "open" || reason === "") {
    return problem(found.status === "open" ? 400 : 409, found.status === "open" ? "weighbridge.void_reason_invalid" : "weighbridge.block_closed");
  }

  s.numberBlocks[index] = { ...found, status: "voided", closedAt: "2026-12-03T10:00:00Z" };
  return json(200, { blockId: id, first: found.next, last: found.last, reason });
});

/** A ticket's filters as the API applies them: site, customer and product, issued from (inclusive) to (exclusive). */
function ticketMatches(url: URL) {
  const value = (name: string) => url.searchParams.get(name);
  const from = value("from");
  const to = value("to");
  return (t: { siteId: string; customerId?: string | null; productId: string; issuedAt: string }) =>
    matches(value("siteId"), t.siteId) && matches(value("customerId"), t.customerId ?? "") && matches(value("productId"), t.productId)
    && (from === null || Date.parse(t.issuedAt) >= Date.parse(from)) && (to === null || Date.parse(t.issuedAt) < Date.parse(to));
}

/** The company's scale tickets (P3.4) and their PDF. */
function ticketRoutes(s: FakeState): Route[] {
  return [
    on("GET", new RegExp(`${base}/daily-closes$`), ({ url }) => {
      const found = s.closes.find((c) => c.siteId === url.searchParams.get("siteId") && c.day === url.searchParams.get("day"));
      return json(200, { close: found?.close ?? null });
    }),
    on("GET", new RegExp(`${base}/tickets$`), ({ url }) => json(200, { items: s.tickets.filter(ticketMatches(url)) })),
    on("GET", new RegExp(`${base}/tickets/export$`), () => file([0x74], "text/csv")),
    on("GET", new RegExp(`${base}/tickets/([^/]+)$`), (_, [id = ""]) => {
      const found = s.tickets.find((t) => t.id === id);
      return found ? json(200, found) : problem(404, "weighbridge.ticket_not_found");
    }),
    on("GET", /^\/api\/v1\/documents\/(scale-tickets|delivery-notes|delivery-notes\/orders|daily-closes)\/[^/]+$/, () => file([0x25, 0x50, 0x44, 0x46], "application/pdf")),
  ];
}

/** Trucks and haulers (P3.2), and the ticket numbering (P3.3): a plate and a name are matched on their letters and digits, as the API does. */
export function weighbridgeRoutes(s: FakeState): Route[] {
  return [...[listHaulers, createHauler, changeHauler, searchTrucks, createTruck, transition, truckRoute].map((route) => route(s)), ...numberingRoutes(s), ...ticketRoutes(s)];
}
