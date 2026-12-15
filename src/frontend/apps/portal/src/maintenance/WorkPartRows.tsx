import { useTranslation } from "@karry/i18n";
import { TextField } from "@karry/ui";
import { LineSet } from "./LineSet";

export interface PartRow { name: string; quantity: string }

/** The parts used, each with its quantity. */
export function PartRows({ rows, quantities, onRows }: { rows: PartRow[]; quantities: (number | null)[]; onRows: (rows: PartRow[]) => void }) {
  const { t } = useTranslation();
  const change = (at: number, part: Partial<PartRow>) => { onRows(rows.map((r, i) => (i === at ? { ...r, ...part } : r))); };
  const add = () => { onRows([...rows, { name: "", quantity: "1" }]); };
  return (
    <LineSet legend={t("portal.workOrders.partsUsed")} add={{ label: t("portal.workOrders.addPart"), run: add }}>
      {rows.map((row, at) => (
        <div key={at} className="flex flex-wrap items-end gap-2">
          <TextField label={t("portal.workOrders.partName")} maxLength={200} value={row.name} onChange={(event) => { change(at, { name: event.currentTarget.value }); }} />
          <TextField label={t("portal.workOrders.quantity")} inputMode="decimal" value={row.quantity} error={quantities[at] === null ? t("portal.workOrders.hoursInvalid") : undefined}
            onChange={(event) => { change(at, { quantity: event.currentTarget.value }); }} />
        </div>
      ))}
    </LineSet>
  );
}
