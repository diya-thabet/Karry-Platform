import type { HaulerInput, Truck, TruckInput } from "../types";
import { json, matches, on, problem, query, stale, testId, versioned, type Route } from "../http";
import { hauler, truck } from "../factories";
import type { FakeState } from "../state";

const base = "^\\/api\\/v1\\/weighbridge";
const haulersPath = new RegExp(`${base}\\/haulers$`);
const haulerPath = new RegExp(`${base}\\/haulers\\/([^/]+)$`);
const trucksPath = new RegExp(`${base}\\/trucks(\\/unknown)?$`);
const truckPath = new RegExp(`${base}\\/trucks\\/([^/]+)$`);
const truckAction = new RegExp(`${base}\\/trucks\\/([^/]+)\\/(verify|archive|restore)$`);

/** A plate or a name as the API compares them: letters and digits only, upper case. */
const key = (text: string) => text.toUpperCase().replace(/[^A-Z0-9]/g, "");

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

/** Trucks and haulers (P3.2): a plate and a name are matched on their letters and digits, as the API does. */
export function weighbridgeRoutes(s: FakeState): Route[] {
  const haulers = versioned(s.haulers, "weighbridge.hauler_not_found");
  const trucks = versioned(s.trucks, "weighbridge.truck_not_found");
  const nameTaken = (name: string | null | undefined, except: string) => s.haulers.some((h) => h.id !== except && key(h.name) === key(name ?? ""));

  const listHaulers = on("GET", haulersPath, ({ url }) => {
    const all = url.searchParams.get("includeArchived") === "true";
    return json(200, { items: s.haulers.filter((h) => all || h.status === "active") });
  });

  const createHauler = on("POST", haulersPath, ({ body }) => {
    const input = body as HaulerInput;
    return nameTaken(input.name, "")
      ? problem(409, "weighbridge.hauler_name_taken")
      : haulers.add(hauler({ id: testId(9500, s.haulers.length + 1), name: input.name ?? "", phone: input.phone ?? null }));
  });

  const changeHauler = on("PUT", haulerPath, ({ body }, [id = ""]) => {
    const input = body as HaulerInput;
    if (nameTaken(input.name, id)) {
      return problem(409, "weighbridge.hauler_name_taken");
    }

    return haulers.with(id, (found, save) => save({ ...found, name: input.name ?? "", phone: input.phone ?? null, status: input.status ?? "active" }));
  });

  const searchTrucks = on("GET", trucksPath, ({ url }) => {
    const plate = key(url.searchParams.get("plate") ?? "");
    const status = query(url, "status");
    return json(200, { items: s.trucks.filter((t) => matches(status, t.status) && t.plateKey.includes(plate)) });
  });

  const createTruck = on("POST", trucksPath, ({ body }, [unknown]) => {
    const input = body as TruckInput;
    const plate = (input.plate ?? "").trim().toUpperCase();
    if (key(plate).length < 2) {
      return problem(400, "weighbridge.truck_plate_invalid");
    }

    if (s.trucks.some((t) => t.plateKey === key(plate))) {
      return problem(409, "weighbridge.truck_plate_taken");
    }

    const status = unknown ? "unverified" : "active";
    return trucks.add(truck({ ...truckDetails(input), id: testId(9600, s.trucks.length + 1), plate, plateKey: key(plate), status }));
  });

  const truckRoute = on("*", truckPath, ({ method, body, ifMatch }, [id = ""]) => trucks.with(id, (found, save) => {
    if (method === "GET") {
      return json(200, found);
    }

    return stale(ifMatch, found.version) ? problem(409, "request.version_conflict") : save({ ...found, ...truckDetails(body as TruckInput) });
  }));

  const transition = on("POST", truckAction, (_, [id = "", action = ""]) => trucks.with(id, (found, save) => {
    const status = statusAfter(action, found.status);
    return status === found.status ? json(200, found) : save({ ...found, status });
  }));

  return [listHaulers, createHauler, changeHauler, searchTrucks, createTruck, transition, truckRoute];
}
