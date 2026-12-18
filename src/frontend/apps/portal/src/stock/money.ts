import { intlLocale, useTranslation } from "@karry/i18n";

/** An amount in the currency of the line it is on; a cost the person may not see is a dash. */
export function useMoney() {
  const { i18n } = useTranslation();
  return (amount: number | string | null | undefined, currency: string) =>
    amount === null || amount === undefined
      ? "—"
      : new Intl.NumberFormat(intlLocale(i18n.language), { style: "currency", currency, maximumFractionDigits: 4 }).format(Number(amount));
}

/** A quantity, to the three decimals the ledger keeps. */
export function useQuantity() {
  const { i18n } = useTranslation();
  return (value: number | string) => new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 3 }).format(Number(value));
}
