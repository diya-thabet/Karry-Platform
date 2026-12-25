import type { Store } from "./api";
import { decimal } from "./receiveDraft";
import type { Transfer, TransferLine, TransferSettlementInput } from "./transferApi";

export type Outcome = "arrived" | "returned" | "written-off";

export interface SettleDraft { outcome: Outcome | ""; quantity: string; serials: readonly string[]; binId: string; reason: string }

/** Goods go back into the store the person is looking at: only its bins are known here. */
export const outcomesIn = (store: Store, transfer: Transfer): readonly Outcome[] => [store.id === transfer.toWarehouseId ? "arrived" : "returned", "written-off"];

/** All that is open of the line, until the person says otherwise. */
export const wholeOf = (line: TransferLine): SettleDraft => ({ outcome: "", quantity: String(line.open), serials: line.openSerials, binId: "", reason: "" });

export const takesBin = (draft: SettleDraft) => draft.outcome === "arrived" || draft.outcome === "returned";

const amountOf = (line: TransferLine, draft: SettleDraft) => (line.openSerials.length > 0 ? String(draft.serials.length) : decimal(draft.quantity));

export function canSettle(line: TransferLine, draft: SettleDraft, hasBins: boolean): boolean {
  const amount = Number(amountOf(line, draft));
  const placed = !hasBins || !takesBin(draft) || draft.binId !== "";
  return draft.outcome !== "" && draft.reason.trim() !== "" && placed && amount > 0 && amount <= Number(line.open);
}

export const toSettlement = (at: number, line: TransferLine, draft: SettleDraft): TransferSettlementInput => ({
  line: at,
  outcome: draft.outcome,
  quantity: amountOf(line, draft),
  serials: line.openSerials.length > 0 ? [...draft.serials] : null,
  binId: takesBin(draft) && draft.binId ? draft.binId : null,
  reason: draft.reason.trim(),
});
