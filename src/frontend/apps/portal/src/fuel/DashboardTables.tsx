import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { DataTable, EmptyState, StatusChip } from "@karry/ui";
import { useStorages } from "./api";
import type { FuelDashboard, IntervalPoint, TankMonth } from "./dashboardApi";
import { useFuelFormat } from "./format";

type Month = FuelDashboard["consumption"]["months"][number];
type Rate = FuelDashboard["consumption"]["rates"][number];

/** A refuel by its time: a link to the storage that lists it, when the caller can read that storage. */
function Refuel({ storageId, label }: { storageId: string; label: string }) {
  const storages = useStorages(true);
  return storages.data?.some((s) => s.id === storageId)
    ? <Link to="/settings/fuel-storages/$storageId" params={{ storageId }} className="text-primary underline underline-offset-4">{label}</Link>
    : <span>{label}</span>;
}

/** Intervals with their two refuels (US-P3-FUEL-08 AC3): the ranking, and a machine's own list. */
export function Intervals({ caption, rows }: { caption: string; rows: IntervalPoint[] }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  return (
    <DataTable<IntervalPoint>
      caption={caption}
      rows={rows}
      rowKey={(point) => point.dispenseId}
      empty={<EmptyState title={t("portal.fuel.dashboard.none")} />}
      columns={[
        { key: "asset", header: t("portal.fuel.dashboard.machine"), cell: (p) => <span translate="no">{p.assetCode}</span> },
        { key: "refuel", header: t("portal.fuel.dashboard.refuel"), cell: (p) => <Refuel storageId={p.storageId} label={format.time(p.at)} /> },
        { key: "before", header: t("portal.fuel.dashboard.previous"), cell: (p) => <Refuel storageId={p.previousStorageId} label={t("portal.fuel.dashboard.previous.open")} /> },
        { key: "rate", header: t("portal.fuel.dashboard.rate"), cell: (p) => t("portal.fuel.dashboard.perUnit", { value: format.number(p.rate), kind: p.meterKind }) },
        { key: "usual", header: t("portal.fuel.dashboard.usual"), cell: (p) => (p.usual == null ? "—" : t("portal.fuel.dashboard.perUnit", { value: format.number(p.usual), kind: p.meterKind })) },
        { key: "excess", header: t("portal.fuel.dashboard.excess"), cell: (p) => (p.excessLitres == null ? "—" : format.number(p.excessLitres)) },
        {
          key: "state",
          header: t("portal.fuel.status"),
          cell: (p) => (p.anomaly
            ? <StatusChip status="warning">{t("portal.fuel.dashboard.above")}</StatusChip>
            : <span>{t(p.estimated ? "portal.fuel.dashboard.estimated" : "portal.fuel.dashboard.usualUse")}</span>),
        },
      ]}
    />
  );
}

export function Months({ rows }: { rows: Month[] }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  const most = Math.max(1, ...rows.map((m) => Number(m.litres)));
  return (
    <DataTable<Month>
      caption={t("portal.fuel.dashboard.months")}
      rows={rows}
      rowKey={(m) => m.month}
      empty={<EmptyState title={t("portal.fuel.dashboard.none")} />}
      columns={[
        { key: "month", header: t("portal.fuel.dashboard.month"), cell: (m) => t("portal.fuel.dashboard.monthName", { month: new Date(`${m.month}T00:00:00Z`) }) },
        { key: "litres", header: t("portal.fuel.dashboard.litres"), cell: (m) => format.number(m.litres) },
        { key: "refuels", header: t("portal.fuel.dashboard.refuels"), cell: (m) => format.number(m.refuels) },
        {
          key: "bar",
          header: t("portal.fuel.dashboard.share"),
          cell: (m) => <span aria-hidden className="block h-3 rounded bg-primary" style={{ width: `${String((Number(m.litres) / most) * 12)}rem` }} />,
        },
      ]}
    />
  );
}

export function Rates({ rows }: { rows: Rate[] }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  return (
    <DataTable<Rate>
      caption={t("portal.fuel.dashboard.rates")}
      rows={rows}
      rowKey={(r) => `${r.assetType}-${r.meterKind}`}
      empty={<EmptyState title={t("portal.fuel.dashboard.none")} />}
      columns={[
        { key: "type", header: t("portal.fuel.dashboard.type"), cell: (r) => t(`portal.assets.type.${r.assetType}`, { defaultValue: r.assetType }) },
        { key: "rate", header: t("portal.fuel.dashboard.rate"), cell: (r) => t("portal.fuel.dashboard.perUnit", { value: format.number(r.rate), kind: r.meterKind }) },
        { key: "litres", header: t("portal.fuel.dashboard.litres"), cell: (r) => format.number(r.litres) },
      ]}
    />
  );
}

export function Tanks({ rows }: { rows: TankMonth[] }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  const litres = (value: number | string | null | undefined) => (value == null ? "—" : format.number(value));
  return (
    <DataTable<TankMonth>
      caption={t("portal.fuel.dashboard.tanks")}
      rows={rows}
      rowKey={(m) => `${m.storageId}-${m.month}`}
      empty={<EmptyState title={t("portal.fuel.dashboard.none")} />}
      columns={[
        { key: "tank", header: t("portal.fuel.code"), cell: (m) => <Refuel storageId={m.storageId} label={m.storageCode} /> },
        { key: "month", header: t("portal.fuel.dashboard.month"), cell: (m) => t("portal.fuel.dashboard.monthName", { month: new Date(`${m.month}T00:00:00Z`) }) },
        { key: "variance", header: t("portal.fuel.dashboard.variance"), cell: (m) => litres(m.variance) },
        { key: "tolerance", header: t("portal.fuel.dashboard.tolerance"), cell: (m) => litres(m.toleranceLitres) },
        {
          key: "state",
          header: t("portal.fuel.status"),
          cell: (m) => {
            if (m.status !== "reconciled") {
              return <StatusChip status="pending">{t("portal.fuel.dashboard.unmeasured")}</StatusChip>;
            }

            return m.exceeds
              ? <StatusChip status="error">{t("portal.fuel.dashboard.beyond")}</StatusChip>
              : <StatusChip status="ok">{t("portal.fuel.dashboard.within")}</StatusChip>;
          },
        },
      ]}
    />
  );
}
