import { useEffect, useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import type { CustomerRow, KarryOfflineDb, OpenTruckRecord } from "@karry/offline";
import { loadPriceData, pricing, type PriceData } from "./deskPrices";
import { minorUnits } from "./priceRules";

/** The desk's price data for this person, null while it loads or when they may not see prices. */
function usePriceData(db: KarryOfflineDb, userId: string, productId: string): PriceData | null {
  const [data, setData] = useState<PriceData | null>(null);
  useEffect(() => {
    void loadPriceData(db, userId, productId).then(setData);
  }, [db, userId, productId]);
  return data;
}

/**
 * The price before signing (P3.5 slice 5c, ADR-0045 §10): the unit price in force today on the site's clock, from the
 * customer's list or the site's, and the amount for the net as the ticket will freeze them. Shown only to a person
 * whose roles read `sales.prices.unit-price` on the site (the weighmaster by default); nothing for anyone else.
 */
export function PricePreview({ db, userId, open, customer, net }: {
  db: KarryOfflineDb; userId: string; open: OpenTruckRecord; customer: CustomerRow | null; net: number | null;
}) {
  const { t, i18n } = useTranslation();
  const data = usePriceData(db, userId, open.productId);
  if (data === null) {
    return null;
  }

  const priced = pricing(data, { open, customer, net }, new Date());
  if (priced === null) {
    return <p className="rounded-xl bg-warning-soft p-4 font-medium">{t("field.desk.noPrice")}</p>;
  }

  const { price, saleUnit, amount } = priced;
  const { currency } = price.version;
  const money = (value: string, digits: number) =>
    new Intl.NumberFormat(intlLocale(i18n.language), { minimumFractionDigits: digits, maximumFractionDigits: 4 }).format(Number(value));
  return (
    <div aria-label={t("field.desk.pricePreview")} role="group" className="flex flex-col gap-1 rounded-xl bg-primary-soft p-4">
      <p>{t(`field.desk.price.${price.source}`, { price: money(price.unitPrice, 0), currency, unit: t(`field.desk.unit.${saleUnit}`) })}</p>
      {amount !== null && <p className="text-2xl font-bold">{t("field.desk.amount", { amount: money(amount, minorUnits(currency)), currency })}</p>}
      {amount === null && net !== null && <p className="text-text-muted">{t("field.desk.amountAtIssue")}</p>}
    </div>
  );
}
