import type { CalibrationSummary, OpeningStock, Storage, StorageInput } from "../../../fuel/api";
import type { FuelPrice } from "../../../fuel/prices";
import { json, on, problem, testId, versioned } from "../http";
import type { FakeState } from "../state";

const storagesPath = /^\/api\/v1\/fuel\/storages$/;
const one = (rest = "") => new RegExp(`^\\/api\\/v1\\/fuel\\/storages\\/([^/]+)${rest}$`);

const notFound = "fuel.storage_not_found";

/** A new storage as the API registers it; a taken code is refused. */
const register = (s: FakeState) => on("POST", storagesPath, ({ body }) => {
  const input = body as StorageInput;
  if (s.storages.some((held) => held.code === input.code)) {
    return problem(409, "fuel.storage_code_taken");
  }

  const storage = {
    id: testId(9700, s.storages.length + 1), siteId: input.siteId ?? "", code: input.code ?? "", kind: input.kind ?? "", product: input.product ?? "",
    name: input.name ?? "", capacityLitres: Number(input.capacityLitres), meterSerial: input.meterSerial ?? null, status: "active", version: '"1"',
  } satisfies Storage;
  return versioned<Storage>(s.storages, notFound).add(storage);
});

const list = (s: FakeState) => on("GET", storagesPath, ({ url }) => {
  const all = url.searchParams.get("includeArchived") === "true";
  return json(200, { items: s.storages.filter((held) => all || held.status === "active") });
});

const get = (s: FakeState) => on("GET", one(), (_ctx, [id = ""]) => versioned(s.storages, notFound).with(id, (held) => json(200, held)));

const change = (s: FakeState) => on("PUT", one(), ({ body }, [id = ""]) => {
  const input = body as StorageInput;
  return versioned(s.storages, notFound).with(id, (held, save) =>
    save({ ...held, name: input.name ?? "", capacityLitres: Number(input.capacityLitres), meterSerial: input.meterSerial ?? null }));
});

const move = (s: FakeState) => on("POST", one("\\/(archive|restore)"), (_ctx, [id = "", action = ""]) =>
  versioned(s.storages, notFound).with(id, (held, save) => save({ ...held, status: action === "archive" ? "archived" : "active" })));

const calibrations = (s: FakeState) => on("GET", one("\\/calibrations"), () => json(200, { items: s.calibrations }));

const addCalibration = (s: FakeState) => on("POST", one("\\/calibrations"), ({ body }) => {
  const input = body as { csv: string; effectiveFrom: string | null };
  const added: CalibrationSummary = { number: s.calibrations.length + 1, effectiveFrom: input.effectiveFrom ?? "2026-12-09", points: input.csv.trim().split("\n").length, inForce: true };
  s.calibrations.splice(0, s.calibrations.length, ...s.calibrations.map((v) => ({ ...v, inForce: false })), added);
  return json(201, added);
});

const openings = (s: FakeState) => on("GET", one("\\/opening-stock"), () => json(200, { items: s.openingStocks }));

/** The fake reads 10 litres a centimetre. */
const declare = (s: FakeState) => on("POST", one("\\/opening-stock"), ({ body }) => {
  const input = body as { dipCm: number; on: string | null; reason: string | null };
  const opening: OpeningStock = {
    number: s.openingStocks.length + 1, on: input.on ?? "2026-12-09", dipCm: input.dipCm, litres: input.dipCm * 10, calibrationNumber: 1,
    reason: input.reason, recordedBy: "keeper-1", recordedAt: "2026-12-09T08:00:00Z",
  };
  s.openingStocks.push(opening);
  return json(201, opening);
});

const reconciliation = (s: FakeState) => on("GET", one("\\/reconciliation"), ({ url }, [id = ""]) => {
  const period = { storageId: id, from: url.searchParams.get("from") ?? "", to: url.searchParams.get("to") ?? "" };
  return json(200, { ...(s.reconciliation ?? { status: "no_opening", ruleEnabled: true }), ...period });
});

const consumption = (s: FakeState) => on("GET", /^\/api\/v1\/fuel\/machines\/([^/]+)\/consumption$/, (_ctx, [id = ""]) =>
  json(200, s.consumption ?? { assetId: id, assetCode: "", intervals: [] }));

const movements = (s: FakeState) => [
  on("GET", one("\\/dips"), () => json(200, { items: s.dips })),
  on("GET", one("\\/deliveries"), () => json(200, { items: s.deliveries })),
  on("GET", one("\\/dispenses"), () => json(200, { items: s.dispenses })),
  on("GET", one("\\/other-uses"), () => json(200, { items: s.otherUses })),
];

/** A site manager's decision on an other use: a decline needs a reason of 10 to 500 characters, and a use is decided once. */
const decide = (s: FakeState) => on("POST", /^\/api\/v1\/fuel\/other-uses\/([^/]+)\/decision$/, ({ body }, [id = ""]) => {
  const input = body as { decision: string; note: string | null };
  const found = s.otherUses.find((use) => use.id === id);
  if (!found) {
    return problem(404, "fuel.other_use_not_found");
  }

  if (found.decision) {
    return problem(409, "fuel.other_use_decided");
  }

  const note = input.note?.trim() ?? "";
  if (input.decision === "decline" && note.length < 10) {
    return problem(400, "fuel.other_use_reason_invalid");
  }

  const decided = { ...found, decision: { verdict: input.decision === "approve" ? "approved" : "declined", note: note === "" ? null : note, decidedBy: "manager-1", decidedAt: "2026-12-09T09:00:00Z" } };
  s.otherUses.splice(s.otherUses.indexOf(found), 1, decided);
  return json(200, decided);
});

const dashboard = (s: FakeState) => on("GET", /^\/api\/v1\/fuel\/dashboard$/, () =>
  json(200, s.fuelDashboard ?? { consumption: { rates: [], months: [], intervals: [], intervalCount: 0, topDeviations: [], heat: [] }, tanks: [] }));

const prices = (s: FakeState) => on("GET", /^\/api\/v1\/fuel\/prices$/, () => json(200, { items: s.fuelPrices }));

const setPrice = (s: FakeState) => on("POST", /^\/api\/v1\/fuel\/prices$/, ({ body }) => {
  const input = body as { month: string; pricePerLitre: number; currency: string };
  const price: FuelPrice = { ...input, setAt: "2026-12-11T08:00:00Z" };
  s.fuelPrices.unshift(price);
  return json(201, price);
});

export const fuelRoutes = (s: FakeState) => [prices(s), setPrice(s), dashboard(s), list(s), register(s), get(s), change(s), move(s), calibrations(s), addCalibration(s), openings(s), declare(s), reconciliation(s), consumption(s), ...movements(s), decide(s)];
