import { intlLocale, useTranslation } from "@karry/i18n";

/** Litres, centimetres and days written in the person's language. */
export function useFuelFormat() {
  const { i18n } = useTranslation();
  const locale = intlLocale(i18n.language);
  return {
    number: (value: number | string) => new Intl.NumberFormat(locale, { maximumFractionDigits: 2 }).format(Number(value)),
    time: (value: string) => new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeStyle: "short" }).format(new Date(value)),
    day: (value: string) => new Intl.DateTimeFormat(locale, { dateStyle: "medium", timeZone: "UTC" }).format(new Date(value)),
  };
}

/** A number typed with a dot or a decimal comma; null when it is not one. */
export function typedNumber(text: string): number | null {
  const trimmed = text.replace(/\s/g, "").replace(",", ".");
  return /^\d+(\.\d+)?$/.test(trimmed) ? Number(trimmed) : null;
}
