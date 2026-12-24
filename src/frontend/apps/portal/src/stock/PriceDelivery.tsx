import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField, useToast } from "@karry/ui";
import type { Bin, Item, SignedDelivery, Store } from "./api";
import { useDeliverySettling } from "./deliveries";
import { pricedRows, toPrices, type TypedPrices } from "./deliveryPrices";
import { BinField, CountField, LotField, type LineFieldProps } from "./LineFields";

export interface GoodsChoices { items: readonly Item[]; bins: readonly Bin[] }

/** The price of a line, and what of it the tablet could get wrong: the lot, the serial numbers and the bin. */
function PriceLine({ choices, ...line }: LineFieldProps & { choices: GoodsChoices }) {
  const { t } = useTranslation();
  const { index, row, onChange } = line;
  const item = choices.items.find((one) => one.id === row.itemId);
  return (
    <fieldset className="grid gap-4 md:grid-cols-3">
      <legend className="mb-2 font-medium" translate="no">{[`${String(index)}.`, item?.sheet.code, item?.sheet.name].filter(Boolean).join(" ")}</legend>
      <TextField label={t("portal.receive.line.price", { index })} value={row.unitPrice} inputMode="decimal" required
        description={row.pack === "" ? undefined : t("portal.deliveries.pricePerPack", { pack: row.pack })} onChange={(e) => { onChange({ unitPrice: e.target.value }); }} />
      <LotField {...line} item={item} />
      {item?.sheet.tracking === "serial" && <CountField {...line} item={item} />}
      <BinField {...line} bins={choices.bins.filter((bin) => bin.status === "active")} />
    </fieldset>
  );
}

/** Gives the price of every line: the goods are then received as any other (ADR-0059 §11). */
export function PriceDelivery({ delivery, store, choices }: { delivery: SignedDelivery; store: Store; choices: GoodsChoices }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { price } = useDeliverySettling(store);
  const [typed, setTyped] = useState<TypedPrices>({});
  const rows = pricedRows(delivery.lines, choices.bins, typed);
  const send = () => {
    price.mutate({ signedDeliveryId: delivery.id, lines: toPrices(rows, choices.items) }, { onSuccess: () => { toast({ status: "ok", title: t("portal.receive.done") }); } });
  };
  return (
    <form className="flex flex-col gap-4" noValidate aria-label={t("portal.deliveries.post")} onSubmit={(event) => { event.preventDefault(); send(); }}>
      <p className="text-text-muted">{t("portal.deliveries.postHint")}</p>
      {rows.map((row, at) => (
        <PriceLine key={at} index={at + 1} row={row} choices={choices} onChange={(values) => { setTyped((all) => ({ ...all, [at]: { ...all[at], ...values } })); }} />
      ))}
      <div><Button type="submit" disabled={price.isPending || rows.some((row) => row.unitPrice.trim() === "")}>{t("portal.deliveries.post")}</Button></div>
    </form>
  );
}
