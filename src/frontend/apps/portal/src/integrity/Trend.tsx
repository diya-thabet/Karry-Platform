import { useTranslation } from "@karry/i18n";
import { DataTable, EmptyState } from "@karry/ui";
import { periodDays, type Dashboard, type DashboardDays } from "./dashboardApi";

interface RuleTrend {
  rule: string;
  total: number;
  counts: number[];
}

/** One line per rule that opened a flag in the period, the busiest first. */
function trends(dashboard: Dashboard | undefined, days: string[]): RuleTrend[] {
  const rules = new Map<string, number[]>();
  for (const day of dashboard?.trend ?? []) {
    const counts = rules.get(day.rule) ?? days.map(() => 0);
    const at = days.indexOf(day.day);
    if (at >= 0) {
      counts[at] = Number(day.opened);
    }

    rules.set(day.rule, counts);
  }

  return [...rules]
    .map(([rule, counts]) => ({ rule, counts, total: counts.reduce((sum, n) => sum + n, 0) }))
    .sort((a, b) => b.total - a.total || a.rule.localeCompare(b.rule));
}

/** One bar per day, each rule on its own scale; the total beside it is the figure to compare. */
function Sparkline({ line, days }: { line: RuleTrend; days: string[] }) {
  const { t } = useTranslation();
  const highest = Math.max(1, ...line.counts);
  const width = 3;

  return (
    <svg role="img" aria-label={t("portal.integrity.dashboard.sparkline", { total: line.total, days: days.length })}
      viewBox={`0 0 ${String(days.length * width)} 24`} preserveAspectRatio="none" className="h-6 w-44 text-primary">
      {line.counts.map((count, i) => {
        const height = count === 0 ? 1 : Math.max(3, (count / highest) * 24);
        return (
          <rect key={days[i]} x={i * width} y={24 - height} width={width - 1} height={height} fill="currentColor" opacity={count === 0 ? 0.25 : 1}>
            <title>{t("portal.integrity.dashboard.dayCount", { day: new Date(`${days[i] ?? ""}T00:00:00Z`), count })}</title>
          </rect>
        );
      })}
    </svg>
  );
}

/** How flags came in, rule by rule (US-P3-INT-01 AC2). */
export function Trend({ dashboard, days, loading }: { dashboard: Dashboard | undefined; days: DashboardDays; loading: boolean }) {
  const { t } = useTranslation();
  const period = periodDays(days, new Date());

  return (
    <section aria-labelledby="integrity-trend" className="flex flex-col gap-3">
      <h2 id="integrity-trend" className="text-base font-semibold">{t("portal.integrity.dashboard.trend")}</h2>
      <DataTable<RuleTrend>
        caption={t("portal.integrity.dashboard.trend")}
        rows={trends(dashboard, period)}
        rowKey={(line) => line.rule}
        loading={loading}
        empty={<EmptyState title={t("portal.integrity.dashboard.trend.empty", { days })} />}
        columns={[
          { key: "rule", header: t("portal.integrity.flags.rule"), cell: (line) => t(`portal.integrity.rule.${line.rule}.title`, { defaultValue: line.rule }) },
          { key: "total", header: t("portal.integrity.dashboard.opened"), cell: (line) => t("portal.integrity.dashboard.number", { value: line.total }) },
          { key: "days", header: t("portal.integrity.dashboard.byDay"), cell: (line) => <Sparkline line={line} days={period} /> },
        ]}
      />
    </section>
  );
}
