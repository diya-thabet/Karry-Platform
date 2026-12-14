import { intlLocale, useTranslation } from "@karry/i18n";
import type { components } from "@karry/api-client";
import { Facts } from "../shell/Facts";

/** The company's settings as read by someone who cannot change them (UI review W-11). */
export function CompanySummary({ tenant }: { tenant: components["schemas"]["TenantResponse"] }) {
  const { t, i18n } = useTranslation();
  const month = new Intl.DateTimeFormat(intlLocale(i18n.language), { month: "long", timeZone: "UTC" })
    .format(Date.UTC(2026, Number(tenant.fiscalYearStartMonth) - 1, 1));

  return (
    <Facts title={t("portal.company.details")} facts={[
      { label: t("portal.company.legalName"), value: tenant.legalName, asWritten: true },
      { label: t("portal.company.colour"), value: tenant.primaryColour, asWritten: true },
      { label: t("portal.company.language"), value: t(`common.language.${tenant.language}`) },
      { label: t("portal.company.currency"), value: tenant.currency },
      { label: t("portal.company.units"), value: t(tenant.unitSystem === "imperial" ? "portal.company.imperial" : "portal.company.metric") },
      { label: t("portal.company.timeZone"), value: tenant.timeZone, asWritten: true },
      { label: t("portal.company.fiscalYear"), value: month },
    ]} />
  );
}
