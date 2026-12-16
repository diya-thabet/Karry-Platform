import { useState } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, SelectField } from "@karry/ui";
import { useAssetTypes } from "../assets/api";
import { useAlerts } from "./alerts";
import { backlogByAge } from "./backlog";
import { useKpis, type Kpis } from "./downtime";
import { useWorkOrders } from "./workOrders";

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

function Waiting() {
  const { t } = useTranslation();
  const orders = useWorkOrders({ status: "", assetId: "" });
  const alerts = useAlerts(false);
  const ages = backlogByAge(orders.data ?? [], new Date());
  return (
    <section aria-labelledby="overview-waiting" className="flex flex-col gap-3">
      <h2 id="overview-waiting" className="text-base font-semibold">{t("portal.overview.waiting")}</h2>
      <dl className="flex flex-wrap gap-3">
        <Card label={t("portal.overview.backlog.week")} value={String(ages.week)} />
        <Card label={t("portal.overview.backlog.month")} value={String(ages.month)} />
        <Card label={t("portal.overview.backlog.older")} value={String(ages.older)} />
        <Card label={t("portal.overview.alerts")} value={String((alerts.data ?? []).length)} />
      </dl>
    </section>
  );
}

/** US-P4-ANA-02: how available the machines are, and what waits to be done. */
export function OverviewPage() {
  const { t } = useTranslation();
  const types = useAssetTypes();
  const [type, setType] = useState("");
  const chosen = type === "" ? (types.data?.[0]?.code ?? "") : type;
  const kpis = useKpis(chosen);
  return (
    <div className="flex flex-col gap-5">
      <h1 className="text-2xl font-bold">{t("portal.overview.title")}</h1>
      <p className="text-text-muted">{t("portal.overview.period")}</p>
      <div className="max-w-xs">
        <SelectField label={t("portal.plans.machineType")} value={chosen} onValueChange={setType} options={(types.data ?? []).map((item) => ({ value: item.code, label: t(`portal.assets.type.${item.code}`) }))} />
      </div>
      {kpis.data && <Totals figures={kpis.data.total} />}
      <Machines rows={kpis.data?.machines ?? []} loading={kpis.isPending && chosen !== ""} />
      <Waiting />
      <div>
        <Button asChild variant="secondary"><Link to="/maintenance/work-orders">{t("portal.workOrders.title")}</Link></Button>
      </div>
    </div>
  );
}
