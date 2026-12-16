import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Dialog } from "@karry/ui";
import type { FittedPart } from "./installed";
import { lifeRows, useTrajectory, type LifeRow } from "./wear";
import { WearChart } from "./WearChart";

function WearDialog({ part, close }: { part: FittedPart; close: () => void }) {
  const { t } = useTranslation();
  const wear = useTrajectory({ installation: part.id });
  return (
    <Dialog open onOpenChange={(open) => { if (!open) { close(); } }} title={`${part.part.partName} · ${part.part.position}`}
      description={t("portal.wear.hint")} closeLabel={t("portal.workOrders.cancelDialog")}>
      {wear.data ? <WearChart wear={wear.data} /> : <p>{t("portal.wear.loading")}</p>}
    </Dialog>
  );
}

/** One part: a bar as long as the days it has left against the longest of the machine. */
function Bar({ row, longest, open }: { row: LifeRow; longest: number; open: () => void }) {
  const { t } = useTranslation();
  const name = `${row.part.part.partName} · ${row.part.part.position}`;
  return (
    <li className="grid items-center gap-2 md:grid-cols-[12rem_1fr_10rem_auto]">
      <span translate="no">{name}</span>
      <svg aria-hidden="true" className="h-3 w-full text-primary">
        {row.days !== null && <rect x="0" y="0" height="100%" rx="4" width={`${String(Math.max(1, (row.days / longest) * 100))}%`} fill="currentColor" />}
      </svg>
      <span>{row.days === null ? t(`portal.installed.why.${row.why ?? "not_enough_data"}`) : t("portal.installed.days", { days: row.days })}</span>
      <Button variant="secondary" aria-label={t("portal.wear.openNamed", { part: name })} onClick={open}>{t("portal.wear.open")}</Button>
    </li>
  );
}

/** US-P4-ANA-01 AC2: the remaining life of everything on the machine, the soonest first. */
export function LifeBars({ parts }: { parts: readonly FittedPart[] }) {
  const { t } = useTranslation();
  const [shown, setShown] = useState<FittedPart | null>(null);
  const rows = lifeRows(parts);
  const longest = Math.max(1, ...rows.map((row) => row.days ?? 0));
  if (rows.length === 0) {
    return null;
  }

  return (
    <div className="flex flex-col gap-2">
      <h3 className="font-semibold">{t("portal.wear.bars")}</h3>
      <ul aria-label={t("portal.wear.bars")} className="flex flex-col gap-2">
        {rows.map((row) => <Bar key={row.part.id} row={row} longest={longest} open={() => { setShown(row.part); }} />)}
      </ul>
      {shown && <WearDialog part={shown} close={() => { setShown(null); }} />}
    </div>
  );
}
