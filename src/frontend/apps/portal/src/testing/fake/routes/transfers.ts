import type { Transfer, TransferInput } from "../../../stock/transferApi";
import { json, on, problem, query, testId, type Route } from "../http";
import type { FakeState } from "../state";

const listPath = /^\/api\/v1\/inventory\/transfers$/;
const onePath = /^\/api\/v1\/inventory\/transfers\/([^/]+)$/;
const stepPath = /^\/api\/v1\/inventory\/transfers\/([^/]+)\/(dispatch|cancel|receive)$/;
const destinationsPath = /^\/api\/v1\/inventory\/warehouses\/[^/]+\/transfer-destinations$/;
const at = "2026-12-24T12:00:00Z";

/** What each step needs and makes, as the server does it. */
const steps: Record<string, { from: Transfer["status"]; refusal: string; makes: Partial<Transfer> }> = {
  dispatch: { from: "prepared", refusal: "inventory.transfer_not_prepared", makes: { status: "dispatched", dispatchedAt: at } },
  cancel: { from: "prepared", refusal: "inventory.transfer_not_prepared", makes: { status: "cancelled", cancelledAt: at } },
  receive: { from: "dispatched", refusal: "inventory.transfer_not_on_road", makes: { status: "received", receivedAt: at } },
};

/** A transfer as the server prepares it: the stores by name, and each line with its item's code and unit. */
function prepare(s: FakeState, { fromWarehouseId = "", toWarehouseId = "", expectedOn = "", lines, ...header }: TransferInput): Transfer {
  const names = new Map([...s.stores, ...s.transferDestinations].map((one) => [one.id, one.name]));
  return {
    ...header, fromWarehouseId, toWarehouseId, expectedOn, id: testId(970, s.transfers.length), siteId: null, number: `TR-2026-${String(s.transfers.length + 1).padStart(4, "0")}`, status: "prepared",
    fromName: names.get(fromWarehouseId) ?? "", toName: names.get(toWarehouseId) ?? "", currency: "TND", preparedAt: at,
    lines: (lines ?? []).map(({ itemId = "", quantity = 0, binId = null, lot = null, serials }) => {
      const { code = "", unit = "pcs" } = s.items.find((item) => item.id === itemId)?.sheet ?? {};
      return { siteId: null, itemId, itemCode: code, quantity, unit, binId, lot, serials: serials ?? [] };
    }),
  };
}

/** Transfers between stores: prepared, then dispatched or cancelled, then received, each once. */
export function transferRoutes(s: FakeState): Route[] {
  return [
    on("GET", destinationsPath, () => json(200, { items: s.transferDestinations })),
    on("GET", listPath, ({ url }) => {
      const store = query(url, "warehouseId");
      return json(200, { items: s.transfers.filter((one) => one.fromWarehouseId === store || one.toWarehouseId === store) });
    }),
    on("GET", onePath, (_, [id]) => {
      const found = s.transfers.find((one) => one.id === id);
      return found ? json(200, found) : problem(404, "inventory.transfer_not_found");
    }),
    on("POST", listPath, ({ body }) => {
      const made = prepare(s, body as TransferInput);
      s.transfers.unshift(made);
      return json(201, made);
    }),
    on("POST", stepPath, (_, [id, name = ""]) => {
      const [found, step] = [s.transfers.find((one) => one.id === id), steps[name]];
      if (!found || !step) {
        return problem(404, "inventory.transfer_not_found");
      }

      return found.status === step.from ? json(200, Object.assign(found, step.makes)) : problem(409, step.refusal);
    }),
  ];
}
