import { Trash2 } from "lucide-react";
import type { ReactNode } from "react";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { MaxLines, type ReceiptLineRow } from "./receiveDraft";

interface ListProps<Row extends ReceiptLineRow> {
  lines: Row[];
  /** A new line, with the key it is told apart by. */
  empty: (key: number) => Row;
  onChange: (lines: Row[]) => void;
  /** The fields of one line. */
  children: (line: { index: number; row: Row; onChange: (values: Partial<Row>) => void }) => ReactNode;
}

/** The lines of a stock document, whatever fields each has: one more, or one less, but never none. */
export function LineList<Row extends ReceiptLineRow>({ lines, empty, onChange, children }: ListProps<Row>) {
  const { t } = useTranslation();
  const change = (key: number, values: Partial<Row>) => { onChange(lines.map((row) => (row.key === key ? { ...row, ...values } : row))); };
  const nextKey = lines.reduce((high, row) => Math.max(high, row.key + 1), 0);
  return (
    <>
      <ul className="flex flex-col gap-4">
        {lines.map((row, position) => (
          <li key={row.key} className="flex flex-wrap items-end gap-3">
            {children({ index: position + 1, row, onChange: (values) => { change(row.key, values); } })}
            {lines.length > 1 && (
              <Button type="button" variant="secondary" aria-label={t("portal.receive.line.remove", { index: position + 1 })} onClick={() => { onChange(lines.filter((other) => other.key !== row.key)); }}>
                <Trash2 aria-hidden className="size-4" />
              </Button>
            )}
          </li>
        ))}
      </ul>
      <div>
        <Button type="button" variant="secondary" disabled={lines.length >= MaxLines} onClick={() => { onChange([...lines, empty(nextKey)]); }}>
          {t("portal.receive.addLine")}
        </Button>
      </div>
    </>
  );
}
