import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { DataTable, EmptyState, ErrorState, StatusChip } from "@karry/ui";
import { useApi } from "../app/api";
import type { ConsumptionLine } from "./api";
import { useFuelFormat } from "./format";

/** The anomalies explained under the table, newest first. */
const Explained = 5;

const causes = ["theft", "reading", "work", "fault"] as const;

function useConsumption(assetId: string) {
  const api = useApi();
  return useQuery({
    queryKey: ["fuel", "machines", assetId, "consumption"],
    queryFn: async () => (await api.GET("/api/v1/fuel/machines/{assetId}/consumption", { params: { path: { assetId } } })).data,
  });
}

const unitOf = (line: ConsumptionLine) => (line.meterKind === "km" ? "km" : "h");

/** What the machine burnt between its refuels, and why a refuel stands out (US-P3-FUEL-06, US-P3-FUEL-07 AC3). */
export function ConsumptionPanel({ assetId }: { assetId: string }) {
  const { t } = useTranslation();
  const report = useConsumption(assetId);
  const lines = report.data?.intervals ?? [];

  return (
    <section aria-labelledby="asset-consumption" className="flex max-w-4xl flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)]">
      <h2 id="asset-consumption" className="text-base font-semibold">{t("portal.fuel.consumption")}</h2>
      {report.isError ? <ErrorState onRetry={() => void report.refetch()} /> : <Intervals lines={lines} loading={report.isPending} />}
      {lines.filter((line) => line.anomaly).slice(0, Explained).map((line) => <Explanation key={line.dispenseId} line={line} />)}
    </section>
  );
}

function Intervals({ lines, loading }: { lines: ConsumptionLine[]; loading: boolean }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  const perUnit = (value: number | string | null | undefined, line: ConsumptionLine) =>
    (value == null ? "—" : t("portal.fuel.consumption.perUnit", { value: format.number(value), unit: unitOf(line) }));

  return (
    <DataTable<ConsumptionLine>
      caption={t("portal.fuel.consumption")} rows={lines} rowKey={(l) => l.dispenseId} loading={loading} empty={<EmptyState title={t("portal.fuel.consumption.empty")} />}
      columns={[
        { key: "at", header: t("portal.fuel.at"), cell: (l) => format.time(l.at) },
        { key: "litres", header: t("portal.fuel.litres"), cell: (l) => format.number(l.litres) },
        { key: "usage", header: t("portal.fuel.consumption.usage"), cell: (l) => (l.usage == null ? "—" : `${format.number(l.usage)} ${unitOf(l)}`) },
        { key: "rate", header: t("portal.fuel.consumption.rate"), cell: (l) => perUnit(l.rate, l) },
        { key: "usual", header: t("portal.fuel.consumption.usual"), cell: (l) => perUnit(l.baseline?.median, l) },
        { key: "state", header: t("portal.fuel.consumption.state"), cell: (l) => <State line={l} /> },
      ]}
    />
  );
}

/** Above normal, estimated (a failed meter), or nothing to say. */
function State({ line }: { line: ConsumptionLine }) {
  const { t } = useTranslation();
  return (
    <span className="flex flex-wrap gap-1">
      {line.anomaly && <StatusChip status="warning">{t("portal.fuel.consumption.anomaly")}</StatusChip>}
      {line.estimated && <StatusChip status="pending">{t("portal.fuel.consumption.estimated")}</StatusChip>}
      {!line.anomaly && !line.estimated && "—"}
    </span>
  );
}

/** A refuel, as a link to the storage whose records list it. */
function RefuelLink({ storageId, at }: { storageId: string; at: string }) {
  const format = useFuelFormat();
  return <Link to="/settings/fuel-storages/$storageId" params={{ storageId }} className="text-primary underline underline-offset-4">{format.time(at)}</Link>;
}

/** One anomaly in words: the two refuels, what was expected and on what basis, and what to look at. */
function Explanation({ line }: { line: ConsumptionLine }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  const unit = unitOf(line);

  return (
    <article className="flex flex-col gap-2 rounded-lg border-[length:var(--karry-border-width)] border-divider p-4">
      <h3 className="font-semibold">{t("portal.fuel.consumption.explainTitle", { at: new Date(line.at), percent: Number(line.deviationPercent) })}</h3>
      <p>{t("portal.fuel.consumption.interval", { from: format.time(line.previousAt), to: format.time(line.at), litres: Number(line.litres), usage: Number(line.usage), unit })}</p>
      <p className="flex flex-wrap gap-2">
        <span>{t("portal.fuel.consumption.refuels")}</span>
        <RefuelLink storageId={line.previousStorageId} at={line.previousAt} />
        <RefuelLink storageId={line.storageId} at={line.at} />
      </p>
      <p className="text-text-muted">
        {t("portal.fuel.consumption.basis", { rate: Number(line.rate), expected: Number(line.baseline?.median), samples: Number(line.baseline?.samples), source: line.baseline?.source ?? "", unit })}
      </p>
      <p>{t("portal.fuel.consumption.causes")}</p>
      <ul className="list-disc ps-5">
        {causes.map((cause) => <li key={cause}>{t(`portal.fuel.consumption.cause.${cause}`)}</li>)}
      </ul>
    </article>
  );
}
