import { useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import type { ExtraRow } from "./arrivalDraft";

/** What came and was not sent, in words: it enters no stock. */
export function ExtraFields({ rows, onChange }: { rows: readonly ExtraRow[]; onChange: (rows: readonly ExtraRow[]) => void }) {
  const { t } = useTranslation();
  const change = (key: number, values: Partial<ExtraRow>) => { onChange(rows.map((row) => (row.key === key ? { ...row, ...values } : row))); };
  const add = () => { onChange([...rows, { key: Math.max(0, ...rows.map((row) => row.key)) + 1, what: "", quantity: "" }]); };
  return (
    <div className="flex flex-col gap-2">
      {rows.map((row, at) => (
        <div key={row.key} className="flex flex-wrap items-end gap-3">
          <TextField label={t("portal.transfers.extra.what", { index: at + 1 })} value={row.what} maxLength={200} onChange={(event) => { change(row.key, { what: event.target.value }); }} />
          <TextField label={t("portal.transfers.extra.quantity", { index: at + 1 })} value={row.quantity} inputMode="decimal" onChange={(event) => { change(row.key, { quantity: event.target.value }); }} />
        </div>
      ))}
      <div><Button type="button" variant="secondary" onClick={add}>{t("portal.transfers.extra.add")}</Button></div>
    </div>
  );
}
