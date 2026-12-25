import type { components } from "@karry/api-client";
import { json, on, testId, type Route } from "../http";
import type { FakeState } from "../state";

const movesPath = /^\/api\/v1\/inventory\/warehouses\/([^/]+)\/bin-moves$/;

/** Stock moved between the bins of a store: kept as asked, the stock itself is left as it is. */
export function binMoveRoutes(s: FakeState): Route[] {
  const list = on("GET", movesPath, (_, [id = ""]) => json(200, { items: s.binMoves[id] ?? [] }));
  const move = on("POST", movesPath, ({ body }, [id = ""]) => {
    const input = body as components["schemas"]["BinMoveRequest"];
    const codeOf = (binId: string | null | undefined) => s.bins[id]?.find((bin) => bin.id === binId)?.code ?? null;
    const lines = (input.lines ?? []).map((line) => {
      const item = s.items.find((one) => one.id === line.itemId);
      return {
        itemId: line.itemId ?? "", itemCode: item?.sheet.code ?? "", quantity: Number(line.quantity), unit: item?.sheet.unit ?? "pcs", lot: line.lot ?? null, serials: line.serials ?? [],
        fromBinId: line.fromBinId ?? null, fromBin: codeOf(line.fromBinId), toBinId: line.toBinId ?? "", toBin: codeOf(line.toBinId) ?? "",
      };
    });
    const made = { id: testId(990, (s.binMoves[id]?.length ?? 0) + 1), lines, movedAt: "2026-12-24T09:00:00Z", movedBy: "test-user" };
    s.binMoves[id] = [made, ...(s.binMoves[id] ?? [])];
    return json(201, made);
  });
  return [list, move];
}
