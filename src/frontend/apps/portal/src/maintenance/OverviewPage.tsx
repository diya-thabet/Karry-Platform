import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, SelectField } from "@karry/ui";
import { useAccess } from "../app/api";
import { useAssetTypes } from "../assets/api";
import { useSites } from "../sites/api";
import { AlertsReadPermission, useAlerts } from "./alerts";
import { useKpis, useWorkBacklog, type Kpis } from "./downtime";
import { OutlookGantt } from "./OutlookGantt";
import { WorkOrdersReadPermission } from "./workOrders";

type Figures = Kpis["total"];
type Row = Kpis["machines"][number];

/** A figure, or why there is none. */
function useFigureText() {
  const { t } = useTranslation();
  return {
    percent: (value: Figures["availability"]) => (value == null ? "—" : t("portal.overview.percent", { value: Number(value) })),
    hours: (value: Figures["mttr"]) => (value == null ? "—" : t("portal.overview.hours", { value: Number(value) })),
    mtbf: (figures: Figures) => (figures.mtbf == null ? t(`portal.overview.noMtbf.${figures.mtbfUnknown ?? "no_failure"}`) : t("portal.overview.hours", { value: Number(figures.mtbf) })),
  };
}

function Card({ label, value }: { label: string; value: string }) {
  return (
    <div className="flex min-w-40 flex-col gap-1 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-4">
      <dt className="text-sm text-text-muted">{label}</dt>
      <dd className="text-2xl font-semibold">{value}</dd>
    </div>
  );
}

function Totals({ figures }: { figures: Figures }) {
  const { t } = useTranslation();
  const text = useFigureText();
  return (
    <dl className="flex flex-wrap gap-3">
      <Card label={t("portal.overview.availability")} value={text.percent(figures.availability)} />
      <Card label={t("portal.overview.mttr")} value={text.hours(figures.mttr)} />
      <Card label={t("portal.overview.mtbf")} value={text.mtbf(figures)} />
      <Card label={t("portal.overview.unplanned")} value={text.hours(figures.unplannedHours)} />
      <Card label={t("portal.overview.planned")} value={text.hours(figures.plannedHours)} />
    </dl>
  );
}

function Machines({ rows, loading }: { rows: Row[]; loading: boolean }) {
  const { t } = useTranslation();
  const text = useFigureText();
  const columns = [
    { key: "machine", header: t("portal.workOrders.machine"), cell: (row: Row) => <Link to="/assets/$assetId" params={{ assetId: row.assetId }}>{row.assetCode}</Link> },
    { key: "availability", header: t("portal.overview.availability"), cell: (row: Row) => text.percent(row.figures.availability) },
    { key: "mttr", header: t("portal.overview.mttr"), cell: (row: Row) => text.hours(row.figures.mttr) },
    { key: "mtbf", header: t("portal.overview.mtbf"), cell: (row: Row) => text.mtbf(row.figures) },
  ];
  return (
    <DataTable<Row> caption={t("portal.overview.machines")} rows={rows} rowKey={(row) => row.assetId} loading={loading}
      empty={<EmptyState title={t("portal.overview.noMachines")} />} columns={columns} />
  );
}

/** A count, or a dash until it is known. */
const count = (value: number | string | undefined) => (value === undefined ? "—" : String(value));

function BacklogCards({ siteId }: { siteId: string }) {
  const { t } = useTranslation();
  const ages = useWorkBacklog({ site: siteId }).data;
  return (
    <>
      <Card label={t("portal.overview.backlog.week")} value={count(ages?.week)} />
      <Card label={t("portal.overview.backlog.month")} value={count(ages?.month)} />
      <Card label={t("portal.overview.backlog.older")} value={count(ages?.older)} />
    </>
  );
}

function AlertsCard() {
  const { t } = useTranslation();
  const alerts = useAlerts(false);
  return <Card label={t("portal.overview.alerts")} value={count(alerts.data?.length)} />;
}

/** What waits to be done, each part only for those who may read it. */
function Waiting({ siteId }: { siteId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const orders = can(WorkOrdersReadPermission);
  const alerts = can(AlertsReadPermission);
  if (!orders && !alerts) {
    return null;
  }

  return (
    <section aria-labelledby="overview-waiting" className="flex flex-col gap-3">
      <h2 id="overview-waiting" className="text-base font-semibold">{t("portal.overview.waiting")}</h2>
      <dl className="flex flex-wrap gap-3">
        {orders && <BacklogCards siteId={siteId} />}
        {alerts && <AlertsCard />}
      </dl>
    </section>
  );
}

/** The type chosen (the first of the catalogue until one is) and the site, empty for all. */
function useOverviewFilters() {
  const types = useAssetTypes();
  const [type, setType] = useState("");
  const [site, setSite] = useState("");
  return { types: types.data ?? [], type: type === "" ? (types.data?.[0]?.code ?? "") : type, setType, site, setSite };
}

function Filters({ filters }: { filters: ReturnType<typeof useOverviewFilters> }) {
  const { t } = useTranslation();
  const sites = useSites();
  const all = "all";
  return (
    <div className="grid max-w-2xl gap-4 md:grid-cols-2">
      <SelectField label={t("portal.plans.machineType")} value={filters.type} onValueChange={filters.setType}
        options={filters.types.map((item) => ({ value: item.code, label: t(`portal.assets.type.${item.code}`) }))} />
      <SelectField label={t("portal.overview.site")} value={filters.site || all} onValueChange={(value) => { filters.setSite(value === all ? "" : value); }}
        options={[{ value: all, label: t("portal.overview.allSites") }, ...(sites.data ?? []).map((site) => ({ value: site.id, label: site.name }))]} />
    </div>
  );
}

/** US-P4-ANA-02: how available the machines are, and what waits to be done. */
export function OverviewPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const filters = useOverviewFilters();
  const kpis = useKpis(filters.type, filters.site);
  return (
    <div className="flex flex-col gap-5">
      <h1 className="text-2xl font-bold">{t("portal.overview.title")}</h1>
      <p className="text-text-muted">{t("portal.overview.period")}</p>
      <Filters filters={filters} />
      {kpis.data && <Totals figures={kpis.data.total} />}
      <Machines rows={kpis.data?.machines ?? []} loading={kpis.isPending && filters.type !== ""} />
      <OutlookGantt type={filters.type} site={filters.site} />
      <Waiting siteId={filters.site} />
      {can(WorkOrdersReadPermission) && (
        <div>
          <Button asChild variant="secondary"><Link to="/maintenance/work-orders">{t("portal.workOrders.title")}</Link></Button>
        </div>
      )}
    </div>
  );
}
