import type { components } from "@karry/api-client";
import { json, on, problem, testId, type Route } from "../http";
import type { FakeState } from "../state";

const adjustmentsPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/adjustments$/;
const decisionPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/adjustments\/([^/]+)\/(approve|reject)$/;
const wornPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/worn-parts$/;

/** Corrections submitted and decided, and worn parts put in quarantine. */
export function stockAdjustmentRoutes(s: FakeState): Route[] {
  const list = on("GET", adjustmentsPath, (_, [id = ""]) => json(200, { items: s.adjustments[id] ?? [] }));
  const submit = on("POST", adjustmentsPath, ({ body }, [id = ""]) => {
    const input = body as components["schemas"]["StockAdjustmentRequest"];
    const lines = (input.lines ?? []).map((line) => {
      const item = s.items.find((one) => one.id === line.itemId);
      return { siteId: null, itemId: line.itemId ?? "", itemCode: item?.sheet.code ?? "", held: 0, quantity: Number(line.quantity), unit: item?.sheet.unit ?? "pcs", serials: line.serials ?? [] };
    });
    const made = { siteId: null, id: testId(970, (s.adjustments[id]?.length ?? 0) + 1), status: "submitted", reason: input.reason ?? "", lines, currency: "MAD", submittedAt: "2026-12-24T09:00:00Z", submittedBy: "test-user" };
    s.adjustments[id] = [made, ...(s.adjustments[id] ?? [])];
    return json(201, made);
  });
  const worn = on("GET", wornPath, (_, [id = ""]) => json(200, { items: s.wornParts[id] ?? [] }));
  const take = on("POST", wornPath, () => json(201, {}));
  return [list, submit, adjustmentDecision(s), worn, take];
}

/** Approves or rejects. A correction whose reason is "moved" is refused: its stock has changed. */
function adjustmentDecision(s: FakeState): Route {
  return on("POST", decisionPath, ({ body }, [id = "", adjustmentId = "", action = ""]) => {
    const found = s.adjustments[id]?.find((one) => one.id === adjustmentId);
    if (!found) {
      return problem(404, "inventory.adjustment_not_found");
    }

    if (action === "approve" && found.reason === "moved") {
      return problem(409, "inventory.adjustment_changed");
    }

    return json(200, Object.assign(found, action === "approve" ? { status: "approved" } : { status: "rejected", rejectedFor: (body as { reason: string }).reason }));
  });
}
