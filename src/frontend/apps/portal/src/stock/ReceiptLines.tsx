import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import type { Bin, Item } from "./api";
import { ReceiveLine } from "./ReceiveLine";
import { emptyLine, MaxLines, type ReceiptLineRow } from "./receiveDraft";

interface LinesProps {
  lines: ReceiptLineRow[];
  choices: { items: readonly Item[]; bins: readonly Bin[] };
  onChange: (lines: ReceiptLineRow[]) => void;
}

/** The lines of a receipt or an opening balance: the same form for both, since both send the same lines. */
export function ReceiptLines({ lines, choices, onChange }: LinesProps) {
  const { t } = useTranslation();
  const change = (key: number, values: Partial<ReceiptLineRow>) => { onChange(lines.map((row) => (row.key === key ? { ...row, ...values } : row))); };
  const nextKey = lines.reduce((high, row) => Math.max(high, row.key + 1), 0);
  return (
    <>
      <ul className="flex flex-col gap-4">
        {lines.map((row, index) => (
          <ReceiveLine
            key={row.key}
            index={index + 1}
            row={row}
            item={choices.items.find((item) => item.id === row.itemId)}
            choices={choices}
            onChange={(values) => { change(row.key, values); }}
            onRemove={lines.length > 1 ? () => { onChange(lines.filter((other) => other.key !== row.key)); } : null}
          />
        ))}
      </ul>
      <div>
        <Button type="button" variant="secondary" disabled={lines.length >= MaxLines} onClick={() => { onChange([...lines, emptyLine(nextKey)]); }}>
          {t("portal.receive.addLine")}
        </Button>
      </div>
    </>
  );
}
