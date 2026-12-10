import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Card, DataTable, ErrorState, Skeleton, StatusChip, TextField } from "@karry/ui";
import { useApi } from "../app/api";
import type { Reconciliation, Storage } from "./api";
import { useFuelFormat } from "./format";

interface Period {
  from: string;
  to: string;
}

/** The longest period one reconciliation covers, in days (the server refuses a longer one). */
const MaxDays = 31;

/** A day as a date field writes it, on the person's own calendar. */
const two = (n: number) => String(n).padStart(2, "0");
const isoDay = (d: Date) => `${String(d.getFullYear())}-${two(d.getMonth() + 1)}-${two(d.getDate())}`;

/** The last seven days: long enough to hold two dips on a site that measures a few times a week. */
function lastWeek(): Period {
  const to = new Date();
  const from = new Date(to);
  from.setDate(from.getDate() - 6);
  return { from: isoDay(from), to: isoDay(to) };
}

/** Both days given, in order, and no more than the server covers at once. */
function valid({ from, to }: Period): boolean {
  const days = (Date.parse(to) - Date.parse(from)) / 86_400_000 + 1;
  return days >= 1 && days <= MaxDays;
}

/** The books of a storage over site days: from the last measure before them to the last one in them. */
function useReconciliation(storageId: string, period: Period) {
  const api = useApi();
  return useQuery({
    queryKey: ["fuel", "storages", storageId, "reconciliation", period.from, period.to],
    queryFn: async () => (await api.GET("/api/v1/fuel/storages/{storageId}/reconciliation", { params: { path: { storageId }, query: period } })).data,
    enabled: valid(period),
  });
}

/** The books of a storage over some days (US-P3-FUEL-04 AC2): what was there, what moved, what is there, and the gap. */
export function ReconciliationCard({ storage }: { storage: Storage }) {
  const { t } = useTranslation();
  const [period, setPeriod] = useState(lastWeek);
  const asked = valid(period);
  const report = useReconciliation(storage.id, period);
  const set = (change: Partial<Period>) => { setPeriod((current) => ({ ...current, ...change })); };

  return (
    <Card>
      <div className="flex flex-col gap-4">
        <h2 className="text-lg font-semibold">{t("portal.fuel.reconciliation")}</h2>
        <div className="flex flex-wrap gap-4">
          <TextField type="date" label={t("portal.fuel.reconciliation.from")} value={period.from} onChange={(event) => { set({ from: event.currentTarget.value }); }} />
          <TextField type="date" label={t("portal.fuel.reconciliation.to")} value={period.to} onChange={(event) => { set({ to: event.currentTarget.value }); }} />
        </div>
        {!asked && <p role="alert">{t("portal.fuel.reconciliation.badPeriod", { days: MaxDays })}</p>}
        {asked && report.isPending && <Skeleton className="h-32" />}
        {asked && report.isError && <ErrorState onRetry={() => void report.refetch()} />}
        {asked && report.data && <Books report={report.data} />}
      </div>
    </Card>
  );
}

interface Line {
  key: string;
  litres: number | string;
  at?: string;
}

/** The lines of the books, in the order they add up; the gap closes them when there is one. */
function lines({ opening, closing, movements, result }: Reconciliation): Line[] {
  const measured = opening && closing ? { opening, closing } : null;
  if (!measured || !movements) {
    return [];
  }

  return [
    { key: "opening", litres: measured.opening.litres, at: measured.opening.at },
    { key: "delivered", litres: movements.delivered },
    { key: "refuelled", litres: movements.refuelled },
    { key: "otherUses", litres: movements.otherUses },
    { key: "closing", litres: measured.closing.litres, at: measured.closing.at },
    ...(result ? [{ key: "variance", litres: result.variance }] : []),
  ];
}

function Books({ report }: { report: Reconciliation }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  if (report.status !== "reconciled") {
    return <p className="text-text-muted">{t(`portal.fuel.reconciliation.${report.status}`, { defaultValue: report.status })}</p>;
  }

  return (
    <div className="flex flex-col gap-3">
      <DataTable<Line>
        caption={t("portal.fuel.reconciliation")} rows={lines(report)} rowKey={(l) => l.key} empty={null}
        columns={[
          { key: "line", header: t("portal.fuel.reconciliation.line"), cell: (l) => t(`portal.fuel.reconciliation.${l.key}`) },
          { key: "litres", header: t("portal.fuel.litres"), cell: (l) => format.number(l.litres) },
          { key: "at", header: t("portal.fuel.at"), cell: (l) => (l.at ? format.time(l.at) : "—") },
        ]}
      />
      <Verdict report={report} />
    </div>
  );
}

/** Whether the gap is more than both the company's tolerance and what the dipstick can tell apart. */
function Verdict({ report }: { report: Reconciliation }) {
  const { t } = useTranslation();
  const { result } = report;
  if (!result) {
    return null;
  }

  return (
    <div className="flex flex-col gap-1">
      <p>
        <StatusChip status={result.exceeds ? "warning" : "ok"}>{t(`portal.fuel.reconciliation.${result.exceeds ? "beyond" : "within"}`)}</StatusChip>
      </p>
      <p className="text-sm text-text-muted">
        {t("portal.fuel.reconciliation.margins", { tolerance: Number(report.tolerancePercent), uncertainty: Number(report.dipUncertainty) })}
      </p>
      {report.ruleEnabled === false && <p className="text-sm text-text-muted">{t("portal.fuel.reconciliation.ruleOff")}</p>}
    </div>
  );
}
