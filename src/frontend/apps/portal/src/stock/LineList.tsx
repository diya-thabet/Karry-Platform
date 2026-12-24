import { Trash2 } from "lucide-react";
import type { ReactNode } from "react";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import type { LineFieldProps } from "./LineFields";
import { emptyLine, MaxLines, type ReceiptLineRow } from "./receiveDraft";

interface ListProps {
  lines: ReceiptLineRow[];
  onChange: (lines: ReceiptLineRow[]) => void;
  /** The fields of one line. */
  children: (line: LineFieldProps) => ReactNode;
}

/** The lines of a stock document, whatever fields each has: one more, or one less, but never none. */
export function LineList({ lines, onChange, children }: ListProps) {
  const { t } = useTranslation();
  const change = (key: number, values: Partial<ReceiptLineRow>) => { onChange(lines.map((row) => (row.key === key ? { ...row, ...values } : row))); };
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
        <Button type="button" variant="secondary" disabled={lines.length >= MaxLines} onClick={() => { onChange([...lines, emptyLine(nextKey)]); }}>
          {t("portal.receive.addLine")}
        </Button>
      </div>
    </>
  );
}
