import { json, on, problem, type Route } from "../http";
import type { FakeState } from "../state";
import type { ReceiptInput } from "../types";

const stockPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/stock$/;
const binsPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/bins$/;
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
  return [stock, bins, receive];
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
