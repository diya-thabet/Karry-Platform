import type { CustomerRow, KarryOfflineDb, OpenTruckRecord, PriceRow, ProductRow } from "@karry/offline";
import { amountOf, dayIn, priceOn, unitPriceField, type DeskPrice } from "./priceRules";

/** What pricing needs from the desk's data. */
export interface PriceData { prices: PriceRow[]; product: ProductRow | undefined; timeZone: string }

/** A ticket's price as the desk shows it: the price in force, the product's sale unit, the amount for the net (null if not the desk's to give). */
export interface DeskPricing { price: DeskPrice; saleUnit: string; amount: string | null }

/**
 * The desk's prices, its site's time zone and the product, only for a person whose roles read unit prices on the site
 * (`fieldAccess`, ADR-0045 §10); null for anyone else.
 */
export async function loadPriceData(db: KarryOfflineDb, userId: string, productId: string): Promise<PriceData | null> {
  const access = await db.fieldAccess.get(userId);
  if (!access?.reads.includes(unitPriceField)) {
    return null;
  }

  const device = await db.device.get("this");
  const site = device ? await db.sites.get(device.siteId) : undefined;
  return { prices: await db.prices.toArray(), product: await db.products.get(productId), timeZone: site?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone };
}

/** The amount is the desk's to give only for a load sold per tonne: a customer invoiced in loose m³ needs the density at issue. */
const perTonne = (product: ProductRow | undefined, customer: CustomerRow | null) => product?.saleUnit === "t" && (customer?.basis ?? "t") === "t";

/** The price in force at `at` on the site's clock and the amount for the net; null when no price is in force. */
export function pricing(data: PriceData, sale: { open: OpenTruckRecord; customer: CustomerRow | null; net: number | null }, at: Date): DeskPricing | null {
  const price = priceOn(data.prices, sale.open.customerId, sale.open.productId, dayIn(data.timeZone, at));
  if (price === null) {
    return null;
  }

  const amount = sale.net !== null && perTonne(data.product, sale.customer) ? amountOf(price.unitPrice, sale.net, price.version.currency) : null;
  return { price, saleUnit: data.product?.saleUnit ?? "t", amount };
}
