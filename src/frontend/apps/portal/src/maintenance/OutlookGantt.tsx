import { Link } from "@tanstack/react-router";
import { intlLocale, useTranslation } from "@karry/i18n";
import { EmptyState } from "@karry/ui";
import { along, useOutlook, type Replacement } from "./outlook";

function useDay() {
  const { i18n } = useTranslation();
  const format = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" });
  return (value: string) => format.format(new Date(`${value}T00:00:00Z`));
}

/** One part's line of the 90 days: an open ring on the day to order, a mark on the day it is replaced. */
function Track({ today, row }: { today: string; row: Replacement }) {
  const { i18n } = useTranslation();
  const rightToLeft = i18n.dir(i18n.language) === "rtl";
  const at = (day: string) => `${String((rightToLeft ? 1 - along(today, day) : along(today, day)) * 96 + 2)}%`;
  return (
    <svg aria-hidden="true" className="h-4 w-full text-primary">
      <line x1="0" x2="100%" y1="50%" y2="50%" className="stroke-divider" />
      {row.orderBy && <line x1={at(row.orderBy)} x2={at(row.date)} y1="50%" y2="50%" stroke="currentColor" strokeWidth={2} strokeDasharray="4 3" />}
      {row.orderBy && <circle cx={at(row.orderBy)} cy="50%" r="4" fill="none" stroke="currentColor" strokeWidth={2} />}
      <circle cx={at(row.date)} cy="50%" r="5" fill="currentColor" />
    </svg>
  );
}

function Row({ today, row }: { today: string; row: Replacement }) {
  const { t } = useTranslation();
  const day = useDay();
  return (
    <li className="grid items-center gap-2 md:grid-cols-[14rem_1fr_16rem]">
      <span><Link to="/assets/$assetId" params={{ assetId: row.assetId }} className="text-primary underline-offset-4 hover:underline">{row.assetCode}</Link> <span translate="no">{`· ${row.partName} · ${row.position}`}</span></span>
      <Track today={today} row={row} />
      <span className="text-sm">
        {t(row.scheduled ? "portal.outlook.scheduledOn" : "portal.outlook.dueOn", { day: day(row.date) })}
        {row.orderBy && ` · ${t("portal.wear.orderBy", { day: day(row.orderBy) })}`}
      </span>
    </li>
  );
}

function Replacements({ today, rows, undated }: { today: string; rows: readonly Replacement[]; undated: number }) {
  const { t } = useTranslation();
  return (
    <>
      {rows.length === 0 ? <EmptyState title={t("portal.outlook.none")} /> : (
        <>
          <p className="text-sm text-text-muted">{t("portal.outlook.key")}</p>
          <ul aria-label={t("portal.outlook.title")} className="flex flex-col gap-2">
            {rows.map((row) => <Row key={row.installationId} today={today} row={row} />)}
          </ul>
        </>
      )}
      {undated > 0 && <p className="text-sm text-text-muted">{t("portal.outlook.undated", { count: undated })}</p>}
    </>
  );
}

/** US-P4-ANA-02 AC1: the replacements of the next 90 days on one line of time each. */
export function OutlookGantt({ type, site }: { type: string; site: string }) {
  const { t } = useTranslation();
  const outlook = useOutlook({ type, site });
  const data = outlook.data;
  return (
    <section aria-labelledby="overview-outlook" className="flex flex-col gap-3">
      <h2 id="overview-outlook" className="text-base font-semibold">{t("portal.outlook.title")}</h2>
      {data && <Replacements today={data.today} rows={data.replacements} undated={Number(data.undated)} />}
    </section>
  );
}
