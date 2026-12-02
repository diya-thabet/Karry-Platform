import { useEffect, useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import type { CustomerRow, KarryOfflineDb, OpenTruckRecord, PriceRow, ProductRow } from "@karry/offline";
import { amountOf, dayIn, minorUnits, priceOn, unitPriceField } from "./priceRules";

/** What the preview needs from the desk's data; null while it loads, or when this person may not see prices. */
interface PriceData { prices: PriceRow[]; product: ProductRow | undefined; timeZone: string }

/** The desk's prices, its site's time zone and the product, only for a person who reads unit prices on the site. */
function usePriceData(db: KarryOfflineDb, userId: string, productId: string): PriceData | null {
  const [data, setData] = useState<PriceData | null>(null);
  useEffect(() => {
    void (async () => {
      const access = await db.fieldAccess.get(userId);
      if (!access?.reads.includes(unitPriceField)) {
        return;
      }

      const device = await db.device.get("this");
      const site = device ? await db.sites.get(device.siteId) : undefined;
      setData({ prices: await db.prices.toArray(), product: await db.products.get(productId), timeZone: site?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone });
    })();
  }, [db, userId, productId]);
  return data;
}

/** The amount is the desk's to show only for a load sold per tonne: a customer invoiced in loose m³ needs the density at issue. */
const perTonne = (product: ProductRow | undefined, customer: CustomerRow | null) => product?.saleUnit === "t" && (customer?.basis ?? "t") === "t";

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

  const price = priceOn(data.prices, open.customerId, open.productId, dayIn(data.timeZone, new Date()));
  if (price === null) {
    return <p className="rounded-xl bg-warning-soft p-4 font-medium">{t("field.desk.noPrice")}</p>;
  }

  const { currency } = price.version;
  const money = (value: string, digits: number) =>
    new Intl.NumberFormat(intlLocale(i18n.language), { minimumFractionDigits: digits, maximumFractionDigits: 4 }).format(Number(value));
  const unit = t(`field.desk.unit.${data.product?.saleUnit ?? "t"}`);
  return (
    <div aria-label={t("field.desk.pricePreview")} role="group" className="flex flex-col gap-1 rounded-xl bg-primary-soft p-4">
      <p>{t(`field.desk.price.${price.source}`, { price: money(price.unitPrice, 0), currency, unit })}</p>
      {net !== null && (perTonne(data.product, customer)
        ? <p className="text-2xl font-bold">{t("field.desk.amount", { amount: money(amountOf(price.unitPrice, net, currency), minorUnits(currency)), currency })}</p>
        : <p className="text-text-muted">{t("field.desk.amountAtIssue")}</p>)}
    </div>
  );
}
