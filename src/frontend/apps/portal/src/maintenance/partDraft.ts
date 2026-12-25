import { decimalText } from "../materials/decimals";
import { lifeUnits, type Part, type PartInput } from "./api";

export type LifeUnit = (typeof lifeUnits)[number];

/** The form's fields, all as typed. */
export interface PartDraft extends Record<LifeUnit, string> {
  name: string;
  category: string;
  assetTypes: string[];
  criticality: string;
  supplier: string;
  leadTimeDays: string;
  /** Part numbers separated by ";": the maker's own, and others'. */
  makerNumbers: string;
  otherNumbers: string;
  abrasionSensitive: boolean;
}

const blank: PartDraft = {
  name: "", category: "wear-part", assetTypes: [], hours: "", km: "", days: "", tonnes: "", criticality: "B",
  supplier: "", leadTimeDays: "", makerNumbers: "", otherNumbers: "", abrasionSensitive: false,
};

export function draftOf(part: Part | null): PartDraft {
  if (!part) {
    return blank;
  }

  const { sheet } = part;
  const lives = Object.fromEntries(sheet.lives.map((life) => [life.unit, String(life.amount)]));
  const numbers = (original: boolean) => (sheet.partNumbers ?? []).filter((n) => n.original === original).map((n) => n.number).join("; ");
  return {
    ...blank,
    ...lives,
    name: sheet.name,
    category: sheet.category,
    assetTypes: [...sheet.assetTypes],
    criticality: sheet.criticality,
    supplier: sheet.supplier ?? "",
    leadTimeDays: String(sheet.leadTimeDays ?? ""),
    makerNumbers: numbers(true),
    otherNumbers: numbers(false),
    abrasionSensitive: sheet.abrasionSensitive ?? false,
  };
}

/** A life typed but not readable as a number. */
export const unreadableLife = (text: string) => text.trim() !== "" && decimalText(text) === null;

/** A lead time typed but not a whole number of days. */
export const unreadableDays = (text: string) => !/^\d*$/.test(text.trim());

const listed = (text: string) => text.split(";").map((value) => value.trim()).filter((value) => value !== "");

/** The draft as the API takes it, or null while a number cannot be read. */
export function inputOf(draft: PartDraft): PartInput | null {
  if (lifeUnits.some((unit) => unreadableLife(draft[unit])) || unreadableDays(draft.leadTimeDays)) {
    return null;
  }

  const days = draft.leadTimeDays.trim();
  return {
    name: draft.name,
    category: draft.category,
    assetTypes: draft.assetTypes,
    lives: lifeUnits.flatMap((unit) => (draft[unit].trim() === "" ? [] : [{ unit, amount: decimalText(draft[unit]) }])),
    criticality: draft.criticality,
    supplier: draft.supplier.trim() || null,
    leadTimeDays: days === "" ? null : Number(days),
    partNumbers: [
      ...listed(draft.makerNumbers).map((number) => ({ number, original: true })),
      ...listed(draft.otherNumbers).map((number) => ({ number, original: false })),
    ],
    abrasionSensitive: draft.abrasionSensitive,
  };
}
