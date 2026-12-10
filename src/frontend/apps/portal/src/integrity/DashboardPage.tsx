import { Link } from "@tanstack/react-router";
import { AlertTriangle, ClipboardClock, Clock, Fuel, Gauge, Scale, Signal, Tablet, Undo2, type LucideIcon } from "lucide-react";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { ErrorState, PageHeader, SelectField, StatCard } from "@karry/ui";
import { useAccess } from "../app/api";
import { useSiteNames } from "../assets/api";
import { Trail } from "../shell/Trail";
import { LeaderboardReadPermission, useDashboard, type Dashboard, type DashboardDays } from "./dashboardApi";
import { Rankings } from "./Rankings";
import { Trend } from "./Trend";

const severities = ["critical", "high", "medium", "low"] as const;
const any = "any";

/** A tile of flags: the open flags it counts, and the rule its link filters the list on when it is one rule. */
interface FlagTile {
  key: string;
  icon: LucideIcon;
  rule?: string;
  counts: (rule: string) => boolean;
}

const flagTiles: FlagTile[] = [
  { key: "continuity", icon: Gauge, rule: "RULE-FO-01", counts: (rule) => rule === "RULE-FO-01" },
  { key: "fuel", icon: Fuel, rule: "RULE-FUEL-05", counts: (rule) => rule === "RULE-FUEL-05" },
  { key: "tank", icon: Signal, rule: "RULE-FUEL-04", counts: (rule) => rule === "RULE-FUEL-04" },
  { key: "ticket", icon: Scale, counts: (rule) => rule.startsWith("RULE-WB-") },
  { key: "clock", icon: Clock, rule: "RULE-FO-03", counts: (rule) => rule === "RULE-FO-03" },
];

const moduleTiles = [
  { tile: "overdue_reviews", icon: ClipboardClock },
  { tile: "reversals", icon: Undo2 },
  { tile: "unsynced_devices", icon: Tablet },
] as const;

/** The morning screen (US-P3-INT-01): what is open, what came in, and for those allowed, who stands out. */
export function DashboardPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const { sites } = useSiteNames();
  const [siteId, setSiteId] = useState("");
  const [days, setDays] = useState<DashboardDays>(30);
  const dashboard = useDashboard(siteId, days);

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/assets", label: t("portal.nav.assets") }, { to: "/assets/integrity", label: t("portal.integrity.flags.title") }]} />}
        title={t("portal.integrity.dashboard.title")}
        description={t("portal.integrity.dashboard.description")}
      />
      <div className="flex flex-wrap items-end gap-3">
        <SelectField label={t("portal.integrity.flags.site")} value={siteId || any} onValueChange={(value) => { setSiteId(value === any ? "" : value); }}
          options={[{ value: any, label: t("portal.integrity.flags.anySite") }, ...sites.map((site) => ({ value: site.id, label: site.name }))]} />
        <SelectField label={t("portal.integrity.dashboard.period")} value={String(days)} onValueChange={(value) => { setDays(value === "90" ? 90 : 30); }}
          options={[30, 90].map((n) => ({ value: String(n), label: t("portal.integrity.dashboard.days", { days: n }) }))} />
      </div>
      {dashboard.isError ? <ErrorState onRetry={() => void dashboard.refetch()} /> : <Tiles dashboard={dashboard.data} />}
      {!dashboard.isError && <Trend dashboard={dashboard.data} days={days} loading={dashboard.isPending} />}
      {can(LeaderboardReadPermission) && <Rankings days={days} />}
    </div>
  );
}

function Tiles({ dashboard }: { dashboard: Dashboard | undefined }) {
  const { t } = useTranslation();
  const open = (counts: (flag: Dashboard["open"][number]) => boolean) =>
    dashboard && t("portal.integrity.dashboard.number", { value: dashboard.open.filter(counts).reduce((sum, flag) => sum + Number(flag.count), 0) });
  const counted = (tile: string) =>
    dashboard && t("portal.integrity.dashboard.number", { value: Number(dashboard.counts.find((found) => found.tile === tile)?.count ?? 0) });
  const list = (rule: string | undefined) => (
    <Link to="/assets/integrity" search={rule ? { rule } : {}} className="text-sm text-primary underline underline-offset-4">{t("portal.integrity.dashboard.see")}</Link>
  );

  return (
    <section aria-label={t("portal.integrity.dashboard.open")} className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
      {severities.map((severity) => (
        <StatCard key={severity} icon={AlertTriangle} label={t(`portal.integrity.dashboard.severity.${severity}`)} value={open((flag) => flag.severity === severity)} />
      ))}
      {flagTiles.map((tile) => (
        <StatCard key={tile.key} icon={tile.icon} label={t(`portal.integrity.dashboard.tile.${tile.key}`)} value={open((flag) => tile.counts(flag.rule))}>
          {list(tile.rule)}
        </StatCard>
      ))}
      {moduleTiles.map(({ tile, icon }) => (
        <StatCard key={tile} icon={icon} label={t(`portal.integrity.dashboard.tile.${tile}`)} value={counted(tile)} />
      ))}
    </section>
  );
}
