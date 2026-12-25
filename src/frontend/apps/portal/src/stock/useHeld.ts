import { useItems } from "./api";
import type { Held } from "./HeldFields";
import { useBins, useStock, type StoreRef } from "./stockApi";

/** What a store has to take from: the items it holds some of. */
export function useHeld(store: StoreRef): Held {
  const stock = (useStock(store).data ?? []).filter((row) => Number(row.quantity) > 0);
  const items = (useItems(false).data ?? []).filter((item) => stock.some((row) => row.itemId === item.id));
  return { items, stock, bins: useBins(store).data ?? [] };
}
