import { intlLocale, useTranslation } from "@karry/i18n";
import { DataTable } from "@karry/ui";
import { drawing, type Segment, type Trajectory } from "./wear";

const dashes = { measured: undefined, estimated: "8 5", projected: "2 5" } as const;

function useWearText() {
  const { t, i18n } = useTranslation();
  const format = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" });
  const number = new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 1 });
  return {
    day: (value: string) => format.format(new Date(`${value}T00:00:00Z`)),
    amount: (value: number | string, unit: string) => `${number.format(Number(value))} ${t(`portal.maintenance.unit.${unit}`)}`,
  };
}

function Line({ segment, kind }: { segment: Segment; kind: keyof typeof dashes }) {
  return <line x1={segment.from.x} y1={segment.from.y} x2={segment.to.x} y2={segment.to.y} stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeDasharray={dashes[kind]} vectorEffect="non-scaling-stroke" />;
}

function Plot({ wear }: { wear: Trajectory }) {
  const { t, i18n } = useTranslation();
  const at = drawing(wear, i18n.dir(i18n.language) === "rtl");
  return (
    <svg role="img" aria-label={t("portal.wear.plot", { part: wear.partName })} viewBox={`0 -4 ${String(at.width)} ${String(at.height + 8)}`} preserveAspectRatio="none" className="h-52 w-full text-primary">
      <line x1={0} x2={at.width} y1={at.height} y2={at.height} className="stroke-divider" vectorEffect="non-scaling-stroke" />
      <line x1={0} x2={at.width} y1={at.ratingY} y2={at.ratingY} className="stroke-divider" vectorEffect="non-scaling-stroke" />
      {at.orderX !== null && <line data-testid="order-line" x1={at.orderX} x2={at.orderX} y1={0} y2={at.height} stroke="currentColor" className="text-text" strokeWidth={1} vectorEffect="non-scaling-stroke" />}
      {at.history.map((segment, i) => <Line key={i} segment={segment} kind={segment.estimated ? "estimated" : "measured"} />)}
      {at.projection && <Line segment={at.projection} kind="projected" />}
    </svg>
  );
}

function Key({ kind, label }: { kind: keyof typeof dashes | "order"; label: string }) {
  return (
    <li className="flex items-center gap-2">
      <svg aria-hidden="true" width="24" height="12" className={kind === "order" ? "text-text" : "text-primary"}>
        {kind === "order"
          ? <line x1="12" y1="0" x2="12" y2="12" stroke="currentColor" strokeWidth={1} />
          : <line x1="0" y1="6" x2="24" y2="6" stroke="currentColor" strokeWidth={2} strokeDasharray={dashes[kind]} />}
      </svg>
      <span>{label}</span>
    </li>
  );
}

/** US-P4-ANA-01 AC1: what a part has used up, where it is heading and when to order its replacement. */
export function WearChart({ wear }: { wear: Trajectory }) {
  const { t } = useTranslation();
  const text = useWearText();
  return (
    <figure className="flex flex-col gap-3">
      <Plot wear={wear} />
      <ul className="flex flex-wrap gap-x-4 gap-y-1 text-sm">
        <Key kind="measured" label={t("portal.wear.measured")} />
        <Key kind="estimated" label={t("portal.wear.estimated")} />
        {wear.projectedEnd && <Key kind="projected" label={t("portal.wear.projected")} />}
        {wear.orderBy && <Key kind="order" label={t("portal.wear.orderBy", { day: text.day(wear.orderBy) })} />}
      </ul>
      <figcaption className="text-sm text-text-muted">
        {t("portal.wear.rating", { rating: text.amount(wear.rating, wear.unit) })}
        {wear.projectedEnd && ` · ${t("portal.wear.ends", { day: text.day(wear.projectedEnd) })}`}
        {wear.why && ` · ${t(`portal.installed.why.${wear.why}`)}`}
      </figcaption>
      <details>
        <summary className="cursor-pointer text-sm text-primary underline-offset-4 hover:underline">{t("portal.wear.table")}</summary>
        <DataTable<Trajectory["points"][number]> caption={t("portal.wear.table")} rows={wear.points} rowKey={(row) => row.day} empty={null}
          columns={[
            { key: "day", header: t("portal.stops.day"), cell: (row) => text.day(row.day) },
            { key: "used", header: t("portal.wear.used"), cell: (row) => text.amount(row.used, wear.unit) },
            { key: "how", header: t("portal.wear.how"), cell: (row) => t(row.estimated ? "portal.wear.estimated" : "portal.wear.measured") },
          ]} />
      </details>
    </figure>
  );
}
