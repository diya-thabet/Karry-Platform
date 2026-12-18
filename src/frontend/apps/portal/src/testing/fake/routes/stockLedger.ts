import { json, on, problem, testId, type Route } from "../http";
import type { FakeState } from "../state";
import type { Opening, ReceiptInput } from "../types";

const stockPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/stock$/;
const binsPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/bins$/;
const openingsPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/openings$/;
const decisionPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/openings\/([^/]+)\/(approve|reject)$/;
const archiveBinPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/bins\/([^/]+)\/archive$/;
const receiptsPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/receipts$/;

/** What a store holds, its bins, and goods received into it (the answer repeats a key it has seen: a replay posts nothing). */
export function stockLedgerRoutes(s: FakeState): Route[] {
  const stock = on("GET", stockPath, (_, [id = ""]) => json(200, { items: s.stock[id] ?? [] }));
  const bins = on("GET", binsPath, (_, [id = ""]) => json(200, { items: s.bins[id] ?? [] }));
  const receive = on("POST", receiptsPath, ({ request, body }, [id = ""]) => {
    const key = request.headers.get("Idempotency-Key") ?? "";
    const replay = s.receiptKeys.includes(key);
    s.receiptKeys.push(key);
    if (!replay) {
      post(s, id, body as ReceiptInput);
    }

    if (s.receiptAnswersLost.count > 0) {
      s.receiptAnswersLost.count--;
      return problem(503, "test.timeout");
    }

    return (body as ReceiptInput).lines?.length ? json(201, { id: key }) : problem(422, "inventory.receipt_lines_invalid");
  });
  return [stock, bins, receive, ...binMoves(s), ...openingRoutes(s)];
}

/** Adding a bin, and archiving one. */
function binMoves(s: FakeState): Route[] {
  const add = on("POST", binsPath, ({ body }, [id = ""]) => {
    const bin = { id: testId(800, (s.bins[id]?.length ?? 0) + 1), code: (body as { code: string }).code.toUpperCase(), name: null, status: "active" };
    s.bins[id] = [...(s.bins[id] ?? []), bin];
    return json(201, bin);
  });
  const archive = on("POST", archiveBinPath, (_, [id = "", binId = ""]) => {
    const bin = s.bins[id]?.find((one) => one.id === binId);
    return bin ? json(200, Object.assign(bin, { status: "archived" })) : problem(404, "inventory.bin_not_found");
  });
  return [add, archive];
}

/** Opening balances: listed, submitted (signed-in person is the submitter), approved into the stock, or rejected with a reason. */
function openingRoutes(s: FakeState): Route[] {
  const list = on("GET", openingsPath, (_, [id = ""]) => json(200, { items: s.openings[id] ?? [] }));
  const submit = on("POST", openingsPath, ({ body }, [id = ""]) => {
    const lines = (body as { lines: ReceiptInput["lines"] }).lines ?? [];
    const opening = {
      siteId: null, id: testId(900, (s.openings[id]?.length ?? 0) + 1), status: "submitted", currency: "MAD", submittedAt: "2026-12-18T09:00:00Z", submittedBy: "test-user",
      lines: lines.map((line) => ({ siteId: null, itemId: line.itemId ?? "", itemCode: s.items.find((one) => one.id === line.itemId)?.sheet.code ?? "", enteredQuantity: Number(line.quantity), quantity: Number(line.quantity), unit: "pcs", serials: [] })),
    } as Opening;
    s.openings[id] = [opening, ...(s.openings[id] ?? [])];
    return json(201, opening);
  });
  const decide = on("POST", decisionPath, ({ body }, [id = "", openingId = "", action = ""]) => {
    const opening = s.openings[id]?.find((one) => one.id === openingId);
    if (!opening) {
      return problem(404, "inventory.opening_not_found");
    }

    Object.assign(opening, action === "approve" ? { status: "approved" } : { status: "rejected", reason: (body as { reason: string }).reason });
    return json(200, opening);
  });
  return [list, submit, decide];
}

/** Puts the lines received into the store's stock, at the price given (one currency, as the stores here have). */
function post(s: FakeState, storeId: string, input: ReceiptInput) {
  const rows = (s.stock[storeId] ??= []);
  for (const line of input.lines ?? []) {
    const item = s.items.find((one) => one.id === line.itemId);
    const quantity = Number(line.quantity);
    const value = quantity * Number(line.unitPrice ?? 0);
    const found = rows.find((row) => row.itemId === line.itemId);
    if (found) {
      const total = { quantity: Number(found.quantity) + quantity, value: Number(found.value ?? 0) + value };
      Object.assign(found, { ...total, averageCost: total.value / total.quantity });
    } else if (item) {
      rows.push({ siteId: null, itemId: item.id, code: item.sheet.code, name: item.sheet.name, quantity, unit: item.sheet.unit, averageCost: value / quantity, value, currency: "MAD", lots: [], placed: [] });
    }
  }
}
