import { Trash2 } from "lucide-react";
import type { ReactNode } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, TextField } from "@karry/ui";
import { MaxPacks, MaxPartNumbers, nextKey, type PackRow, type PartNumberRow } from "./itemDraft";

interface ListProps<R> {
  rows: R[];
  editable: boolean;
  onChange: (rows: R[]) => void;
}

/** The numbers the part is ordered by, the machine maker's own ticked. */
export function PartNumbers({ rows, editable, onChange }: ListProps<PartNumberRow>) {
  const { t } = useTranslation();
  const change = (key: number, values: Partial<PartNumberRow>) => {
    onChange(rows.map((row) => (row.key === key ? { ...row, ...values } : row)));
  };
  return (
    <Rows
      title={t("portal.items.partNumbers")}
      add={t("portal.items.partNumbers.add")}
      full={rows.length >= MaxPartNumbers}
      editable={editable}
      onAdd={() => { onChange([...rows, { key: nextKey(rows), number: "", original: false }]); }}
    >
      {rows.map((row, index) => (
        <li key={row.key} className="flex flex-wrap items-end gap-3">
          <TextField label={t("portal.items.partNumbers.number", { index: index + 1 })} value={row.number} onChange={(e) => { change(row.key, { number: e.target.value }); }} />
          <Checkbox label={t("portal.items.partNumbers.original")} checked={row.original} onChange={(e) => { change(row.key, { original: e.target.checked }); }} />
          {editable && (
            <Remove label={t("portal.items.partNumbers.remove", { index: index + 1 })} onClick={() => { onChange(rows.filter((other) => other.key !== row.key)); }} />
          )}
        </li>
      ))}
    </Rows>
  );
}

/** The packs the item is bought or counted in, each a number of base units. */
export function Packs({ rows, editable, unit, onChange }: ListProps<PackRow> & { unit: string }) {
  const { t } = useTranslation();
  const change = (key: number, values: Partial<PackRow>) => {
    onChange(rows.map((row) => (row.key === key ? { ...row, ...values } : row)));
  };
  return (
    <Rows
      title={t("portal.items.packs")}
      add={t("portal.items.packs.add")}
      full={rows.length >= MaxPacks}
      editable={editable}
      onAdd={() => { onChange([...rows, { key: nextKey(rows), name: "", quantity: "" }]); }}
    >
      {rows.map((row, index) => (
        <li key={row.key} className="flex flex-wrap items-end gap-3">
          <TextField label={t("portal.items.packs.name", { index: index + 1 })} value={row.name} onChange={(e) => { change(row.key, { name: e.target.value }); }} />
          <TextField
            label={t("portal.items.packs.quantity", { index: index + 1, unit: t(`portal.items.unit.${unit}`) })}
            value={row.quantity}
            inputMode="decimal"
            onChange={(e) => { change(row.key, { quantity: e.target.value }); }}
          />
          {editable && (
            <Remove label={t("portal.items.packs.remove", { index: index + 1 })} onClick={() => { onChange(rows.filter((other) => other.key !== row.key)); }} />
          )}
        </li>
      ))}
    </Rows>
  );
}

function Rows({ title, add, full, editable, onAdd, children }: { title: string; add: string; full: boolean; editable: boolean; onAdd: () => void; children: ReactNode }) {
  return (
    <fieldset disabled={!editable} className="flex flex-col gap-3">
      <legend className="mb-2 font-semibold">{title}</legend>
      <ul className="flex flex-col gap-3">{children}</ul>
      {editable && !full && (
        <div>
          <Button type="button" variant="secondary" onClick={onAdd}>{add}</Button>
        </div>
      )}
    </fieldset>
  );
}

function Remove({ label, onClick }: { label: string; onClick: () => void }) {
  return (
    <Button type="button" variant="secondary" aria-label={label} onClick={onClick}>
      <Trash2 aria-hidden className="size-4" />
    </Button>
  );
}
