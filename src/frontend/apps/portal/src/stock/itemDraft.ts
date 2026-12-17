import type { Item, ItemInput } from "./api";

export const itemCategories = ["spare-part", "consumable", "filter", "lubricant", "tyre", "safety", "other"] as const;
export const itemUnits = ["pcs", "l", "kg", "t"] as const;
export const itemTrackings = ["none", "lot", "serial"] as const;
export const itemCriticalities = ["A", "B", "C"] as const;

export const MaxPartNumbers = 10;
export const MaxPacks = 5;

/** A row of a list in the form: `key` only tells the rows apart on screen. */
export interface PartNumberRow {
  key: number;
  number: string;
  original: boolean;
}

export interface PackRow {
  key: number;
  name: string;
  /** As typed: the API receives the text, so the decimal stays exact. */
  quantity: string;
}

export type ItemDraft = ReturnType<typeof toDraft>;

const emptySheet: Item["sheet"] = { code: "", name: "", category: "spare-part", unit: "pcs", tracking: "none", criticality: "C" };

const partNumberRows = (sheet: Item["sheet"]) => (sheet.partNumbers ?? []).map((one, key): PartNumberRow => ({ key, number: one.number, original: one.original }));

const packRows = (sheet: Item["sheet"]) => (sheet.packs ?? []).map((pack, key): PackRow => ({ key, name: pack.name, quantity: String(pack.quantity) }));

export function toDraft(item: Item | null) {
  const sheet = item?.sheet ?? emptySheet;
  const { code, name, category, unit, tracking, criticality } = sheet;
  return { code, name, category, unit, tracking, criticality, partNumbers: partNumberRows(sheet), packs: packRows(sheet) };
}

export const nextKey = (rows: readonly { key: number }[]) => rows.reduce((highest, row) => Math.max(highest, row.key + 1), 0);

/** The draft as the API takes it: rows left empty are dropped, and a decimal comma is a decimal point. */
export function toInput(draft: ItemDraft): ItemInput {
  return {
    ...draft,
    partNumbers: draft.partNumbers.filter((row) => row.number.trim() !== "").map(({ number, original }) => ({ number, original })),
    packs: draft.packs
      .filter((row) => row.name.trim() !== "" || row.quantity.trim() !== "")
      .map((row) => ({ name: row.name, quantity: row.quantity.trim().replace(",", ".") || "0" })),
  };
}
