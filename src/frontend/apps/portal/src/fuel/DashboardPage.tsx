import { AlertTriangle, Droplets, Fuel, Gauge } from "lucide-react";
import { useState, type ReactNode } from "react";
import { useTranslation } from "@karry/i18n";
import { EmptyState, ErrorState, PageHeader, PageSkeleton, SelectField, StatCard } from "@karry/ui";
import { useAccess } from "../app/api";
import { useSiteNames } from "../assets/api";
import { Trail } from "../shell/Trail";
import { StoragesReadPermission, useStorages } from "./api";
import { dashboardPeriods, lastDays, useFuelDashboard, type FuelDashboard } from "./dashboardApi";
import { Intervals, Months, Rates, Tanks } from "./DashboardTables";
import { useFuelFormat } from "./format";
import { Heatmap } from "./Heatmap";
import { Scatter } from "./Scatter";

/** The most days the heatmap draws: longer periods show their end. */
const heatDays = 90;

/** The site first shown: one with a tank or a bowser, when there is one. Empty until both lists are in. */
function useFirstFuelSite(): string {
  const { sites } = useSiteNames();
  const storages = useStorages(true);
  if (storages.isPending) {
    return "";
  }

  return (sites.find((site) => storages.data?.some((storage) => storage.siteId === site.id)) ?? sites[0])?.id ?? "";
}

/** The dashboard for who may read the storages; anyone else is told, not left waiting. */
export function FuelDashboardPage() {
  const { t } = useTranslation();
  const { loaded, can } = useAccess();
  if (loaded && !can(StoragesReadPermission)) {
    return <EmptyState title={t("portal.fuel.dashboard.notAllowed")} />;
  }

  return <SiteDashboard />;
}

/** One site's fuel at a glance (US-P3-FUEL-08), with the way down to the refuels behind each figure. */
function SiteDashboard() {
  const { t } = useTranslation();
  const { sites } = useSiteNames();
  const [chosen, setChosen] = useState("");
  const [days, setDays] = useState<number>(dashboardPeriods[0]);
  const first = useFirstFuelSite();
  const siteId = chosen || first;
  const dashboard = useFuelDashboard(siteId, days);

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }, { to: "/settings/fuel-storages", label: t("portal.fuel.title") }]} />}
        title={t("portal.fuel.dashboard.title")}
        description={t("portal.fuel.dashboard.description")}
      />
      <div className="flex flex-wrap items-end gap-3">
        <SelectField label={t("portal.fuel.site")} value={siteId} onValueChange={setChosen} options={sites.map((site) => ({ value: site.id, label: site.name }))} />
        <SelectField label={t("portal.fuel.dashboard.period")} value={String(days)} onValueChange={(value) => { setDays(Number(value)); }}
          options={dashboardPeriods.map((count) => ({ value: String(count), label: t("portal.integrity.dashboard.days", { days: count }) }))} />
      </div>
      {dashboard.isError ? <ErrorState onRetry={() => void dashboard.refetch()} /> : <Board key={`${siteId}-${String(days)}`} found={dashboard.data} days={days} />}
    </div>
  );
}

function Section({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section aria-labelledby={id} className="flex flex-col gap-3">
      <h2 id={id} className="text-base font-semibold">{title}</h2>
      {children}
    </section>
  );
}

function Tiles({ found }: { found: FuelDashboard }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  const { months, intervals } = found.consumption;
  const total = (count: (month: (typeof months)[number]) => number) => format.number(months.reduce((sum, month) => sum + count(month), 0));
  return (
    <section aria-label={t("portal.fuel.dashboard.totals")} className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      <StatCard icon={Droplets} label={t("portal.fuel.dashboard.litres")} value={total((month) => Number(month.litres))} />
      <StatCard icon={Fuel} label={t("portal.fuel.dashboard.refuels")} value={total((month) => Number(month.refuels))} />
      <StatCard icon={AlertTriangle} label={t("portal.fuel.dashboard.anomalies")} value={format.number(intervals.filter((p) => p.anomaly).length)} />
      <StatCard icon={Gauge} label={t("portal.fuel.dashboard.tanksBeyond")} value={format.number(found.tanks.filter((m) => m.exceeds).length)} />
    </section>
  );
}

function Board({ found, days }: { found: FuelDashboard | undefined; days: number }) {
  const { t } = useTranslation();
  const [machine, setMachine] = useState("");

  if (!found) {
    return <PageSkeleton />;
  }

  const { consumption } = found;
  if (consumption.months.length === 0 && found.tanks.length === 0) {
    return <EmptyState title={t("portal.fuel.dashboard.none")} />;
  }

  const kinds = [...new Set(consumption.intervals.map((p) => p.meterKind))].sort((a, b) => a.localeCompare(b));
  const machines = [...new Map(consumption.heat.map((c) => [c.assetId, c.assetCode]))].sort((a, b) => a[1].localeCompare(b[1]));
  const chosen = consumption.intervals.filter((p) => p.assetId === machine).reverse();
  return (
    <>
      <Tiles found={found} />
      <Section id="fuel-months" title={t("portal.fuel.dashboard.months")}><Months rows={consumption.months} /></Section>
      <Section id="fuel-rates" title={t("portal.fuel.dashboard.rates")}><Rates rows={consumption.rates} /></Section>
      <Section id="fuel-top" title={t("portal.fuel.dashboard.top")}><Intervals caption={t("portal.fuel.dashboard.top")} rows={consumption.topDeviations} /></Section>
      <Section id="fuel-tanks" title={t("portal.fuel.dashboard.tanks")}><Tanks rows={found.tanks} /></Section>
      <Section id="fuel-scatter" title={t("portal.fuel.dashboard.scatter")}>
        {Number(consumption.intervalCount) > consumption.intervals.length && (
          <p className="text-sm text-text-muted">{t("portal.fuel.dashboard.scatter.capped", { shown: consumption.intervals.length, count: Number(consumption.intervalCount) })}</p>
        )}
        {kinds.map((kind) => <Scatter key={kind} kind={kind} points={consumption.intervals.filter((p) => p.meterKind === kind)} onSelect={setMachine} />)}
      </Section>
      <Section id="fuel-heat" title={t("portal.fuel.dashboard.heat")}>
        {days > heatDays && <p className="text-sm text-text-muted">{t("portal.fuel.dashboard.heat.recent", { days: heatDays })}</p>}
        <Heatmap cells={consumption.heat} days={lastDays(Math.min(days, heatDays), new Date())} onSelect={setMachine} />
      </Section>
      <Section id="fuel-machine" title={t("portal.fuel.dashboard.drill")}>
        <SelectField label={t("portal.fuel.dashboard.machine")} value={machine} onValueChange={setMachine}
          options={machines.map(([value, label]) => ({ value, label }))} />
        {machine && <Intervals caption={t("portal.fuel.dashboard.drill")} rows={chosen} />}
      </Section>
    </>
  );
}
