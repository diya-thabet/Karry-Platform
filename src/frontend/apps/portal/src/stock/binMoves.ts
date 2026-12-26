import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import { StockReadPermission, type BinMoveInput, type Item, type StockRow } from "./api";
import { emptyLine, toLines, type ReceiptLineRow } from "./receiveDraft";
import { stockKey, type StoreRef } from "./stockApi";
import { useKeptKey } from "../app/useKeptKey";

/** Where stock is that has no bin yet, among the bins to choose from. */
export const Unplaced = "unplaced";

/** A line of the form: `binId` is the bin it leaves, or {@link Unplaced}. */
export interface MoveRow extends ReceiptLineRow {
  toBinId: string;
}

export const emptyMoveLine = (key: number): MoveRow => ({ ...emptyLine(key), toBinId: "" });

/** How much of the item (of one lot when it has lots) lies where: in each bin, and in none. */
export function lyingWhere(row: StockRow | undefined, lot: string): { bin: string | null; quantity: number }[] {
  const placed = (row?.placed ?? []).filter((one) => (one.lot ?? "") === lot).map((one) => ({ bin: one.bin, quantity: Number(one.quantity) }));
  const held = lot === "" ? row?.quantity : row?.lots.find((one) => one.lot === lot)?.quantity;
  const loose = Math.round((Number(held ?? 0) - placed.reduce((sum, one) => sum + one.quantity, 0)) * 1000) / 1000;
  return loose > 0 ? [{ bin: null, quantity: loose }, ...placed] : placed;
}

/** The request: stock that has no bin yet names none. */
export function toMove(rows: readonly MoveRow[], items: readonly Item[]): BinMoveInput {
  const lines = toLines(rows, items).map(({ itemId = "", quantity, lot, serials }, index) => {
    const { binId = "", toBinId = "" } = rows[index] ?? {};
    return { itemId, quantity: quantity ?? "0", lot: lot ?? null, serials: serials ?? null, fromBinId: binId === Unplaced || binId === "" ? null : binId, toBinId: toBinId || null };
  });
  return { lines };
}

/** Whether every line says where it comes from and where it goes: the server cannot tell "no bin yet" from one forgotten. */
export const saysWhere = (rows: readonly MoveRow[]) => rows.every((row) => row.itemId !== "" && row.binId !== "" && row.toBinId !== "");

const movesKey = (store: StoreRef) => ["inventory", "stores", store.id, "bin-moves"] as const;

/** What was moved in the store, newest first as the API gives them. */
export function useBinMoves(store: StoreRef) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: movesKey(store),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}/bin-moves", { params: { path: { warehouseId: store.id } } })).data?.items ?? [],
    enabled: can(StockReadPermission),
  });
}

/** Moves stock. A refusal reads the stock again too: it may lie elsewhere by now. */
export function useMoveStock(store: StoreRef) {
  const api = useApi();
  const queryClient = useQueryClient();
  const key = useKeptKey();
  return useMutation({
    mutationFn: (body: BinMoveInput) => key.send(body, async (headers) =>
      (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/bin-moves", { params: { path: { warehouseId: store.id } }, headers, body })).data),
    onSettled: async () => {
      await queryClient.invalidateQueries({ queryKey: movesKey(store) });
      await queryClient.invalidateQueries({ queryKey: stockKey(store) });
    },
  });
}
