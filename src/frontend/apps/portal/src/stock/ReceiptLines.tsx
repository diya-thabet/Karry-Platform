import type { Bin, Item } from "./api";
import { LineList } from "./LineList";
import { ReceiveLine } from "./ReceiveLine";
import { emptyLine, type ReceiptLineRow } from "./receiveDraft";

interface LinesProps {
  lines: ReceiptLineRow[];
  choices: { items: readonly Item[]; bins: readonly Bin[] };
  onChange: (lines: ReceiptLineRow[]) => void;
}

/** The lines of a receipt or an opening balance: the same form for both, since both send the same lines. */
export function ReceiptLines({ lines, choices, onChange }: LinesProps) {
  return <LineList lines={lines} empty={emptyLine} onChange={onChange}>{(line) => <ReceiveLine {...line} choices={choices} />}</LineList>;
}
