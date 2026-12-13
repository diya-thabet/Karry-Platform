import { intlLocale, useTranslation } from "@karry/i18n";

/** Dates and times as the person reads them. */
export function useFormat() {
  const { i18n } = useTranslation();
  return {
    number: (value: number | string) => new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 1 }).format(Number(value)),
    date: (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" }).format(new Date(`${value.slice(0, 10)}T00:00:00Z`)),
    dateTime: (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(value)),
  };
}
