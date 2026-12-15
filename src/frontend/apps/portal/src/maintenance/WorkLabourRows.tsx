import { useTranslation } from "@karry/i18n";
import { SelectField, TextField } from "@karry/ui";
import { LineSet } from "./LineSet";

export interface LabourRow { mechanic: string; hours: string }

interface Planned { value: string; label: string }

/** The hours each planned mechanic worked. */
export function LabourRows({ rows, hours, planned, onRows }: { rows: LabourRow[]; hours: (number | null)[]; planned: Planned[]; onRows: (rows: LabourRow[]) => void }) {
  const { t } = useTranslation();
  const change = (at: number, part: Partial<LabourRow>) => { onRows(rows.map((r, i) => (i === at ? { ...r, ...part } : r))); };
  const add = () => { onRows([...rows, { mechanic: planned[0]?.value ?? "", hours: "" }]); };
  return (
    <LineSet legend={t("portal.workOrders.labour")} add={{ label: t("portal.workOrders.addLabour"), run: add }} canAdd={planned.length > 0}>
      {rows.map((row, at) => (
        <div key={at} className="flex flex-wrap items-end gap-2">
          <SelectField label={t("portal.workOrders.mechanic")} value={row.mechanic} options={planned} onValueChange={(value) => { change(at, { mechanic: value }); }} />
          <TextField label={t("portal.workOrders.hours")} inputMode="decimal" value={row.hours} error={hours[at] === null ? t("portal.workOrders.hoursInvalid") : undefined}
            onChange={(event) => { change(at, { hours: event.currentTarget.value }); }} />
        </div>
      ))}
    </LineSet>
  );
}
