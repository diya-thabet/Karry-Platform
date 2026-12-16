import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState } from "@karry/ui";
import { useAccess } from "../app/api";
import { AcceptStopDialog } from "./AcceptStopDialog";
import { useProposals, type Proposals, type Stop, type StopItem } from "./stops";
import { WorkOrdersManagePermission } from "./workOrders";

function useDay() {
  const { i18n } = useTranslation();
  const format = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" });
  return (value: string) => format.format(new Date(`${value}T00:00:00Z`));
}

function Items({ stop }: { stop: Stop }) {
  const { t } = useTranslation();
  const day = useDay();
  const columns = [
    { key: "item", header: t("portal.stops.item"), cell: (row: StopItem) => row.name },
    { key: "due", header: t("portal.stops.due"), cell: (row: StopItem) => day(row.dueDate) },
    { key: "early", header: t("portal.stops.early"), cell: (row: StopItem) => t("portal.stops.days", { value: Number(row.daysEarly) }) },
    { key: "given", header: t("portal.stops.given"), cell: (row: StopItem) => (row.sacrificedPercent == null ? "—" : t("portal.overview.percent", { value: Number(row.sacrificedPercent) })) },
  ];
  return <DataTable<StopItem> caption={t("portal.stops.items")} rows={stop.items} rowKey={(row) => row.id} empty={null} columns={columns} />;
}

/** One proposed stop: what it does, what it saves and what it gives up. */
function StopCard({ stop, accept }: { stop: Stop; accept: (() => void) | null }) {
  const { t } = useTranslation();
  const day = useDay();
  const title = t("portal.stops.of", { machine: stop.assetCode, day: day(stop.date) });
  return (
    <section aria-label={title} className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="text-base font-semibold">{title}</h2>
      <p className="text-text-muted">{t("portal.stops.saves", { saved: Number(stop.stopsSaved), minutes: Number(stop.knownMinutes), unknown: Number(stop.itemsOfUnknownDuration) })}</p>
      <Items stop={stop} />
      {accept && <div><Button onClick={accept}>{t("portal.stops.plan")}</Button></div>}
    </section>
  );
}

function NotPlaced({ rows }: { rows: Proposals["notPlaced"] }) {
  const { t } = useTranslation();
  if (rows.length === 0) {
    return null;
  }

  return (
    <section aria-labelledby="stops-not-placed" className="flex flex-col gap-2">
      <h2 id="stops-not-placed" className="text-base font-semibold">{t("portal.stops.notPlaced")}</h2>
      <ul className="flex flex-col gap-1">
        {rows.map((row) => <li key={`${row.assetId}-${row.id}`}>{`${row.assetCode} · ${row.name}`}{row.why && <span className="text-text-muted">{` — ${t(`portal.installed.why.${row.why}`)}`}</span>}</li>)}
      </ul>
    </section>
  );
}

/** US-P4-MNT-14: the stops that do several things at once. */
export function StopsPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const proposals = useProposals();
  const [chosen, setChosen] = useState<Stop | null>(null);
  const stops = proposals.data?.stops ?? [];
  const manage = can(WorkOrdersManagePermission);
  return (
    <div className="flex max-w-4xl flex-col gap-5">
      <h1 className="text-2xl font-bold">{t("portal.stops.title")}</h1>
      <p className="text-text-muted">{t("portal.stops.intro")}</p>
      {!proposals.isPending && stops.length === 0 && <EmptyState title={t("portal.stops.none")} />}
      {stops.map((stop) => (
        <StopCard key={`${stop.assetId}-${stop.date}`} stop={stop} accept={manage && stop.siteId ? () => { setChosen(stop); } : null} />
      ))}
      <NotPlaced rows={proposals.data?.notPlaced ?? []} />
      {chosen?.siteId && <AcceptStopDialog stop={chosen} siteId={chosen.siteId} close={() => { setChosen(null); }} />}
    </div>
  );
}
