import type { Item } from "./api";
import { emptyLine, today, toLines, type ReceiptLineRow } from "./receiveDraft";
import type { StoreRef } from "./stockApi";
import type { TransferInput } from "./transferApi";

export interface TransferDraft {
  toWarehouseId: string;
  expectedOn: string;
  carrier: string;
  vehicle: string;
  driver: string;
  note: string;
  lines: ReceiptLineRow[];
}

export const emptyTransfer = (): TransferDraft => ({ toWarehouseId: "", expectedOn: today(), carrier: "", vehicle: "", driver: "", note: "", lines: [emptyLine(0)] });

const typed = (text: string) => text.trim() || null;

export function toTransfer(from: StoreRef, draft: TransferDraft, items: readonly Item[]): TransferInput {
  return {
    fromWarehouseId: from.id,
    toWarehouseId: draft.toWarehouseId,
    carrier: typed(draft.carrier),
    vehicle: typed(draft.vehicle),
    driver: typed(draft.driver),
    expectedOn: draft.expectedOn,
    note: typed(draft.note),
    lines: toLines(draft.lines, items).map(({ itemId = "", quantity, pack, lot, serials, binId }) => ({ itemId, quantity: quantity ?? "0", pack: pack ?? null, binId: binId ?? null, lot: lot ?? null, serials: serials ?? null })),
  };
}
