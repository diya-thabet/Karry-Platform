import { useTranslation } from "@karry/i18n";
import { TextField } from "@karry/ui";
import type { Bin, Item } from "./api";
import { BinField, CountField, ItemField, LotField, PackField, type LineFieldProps } from "./LineFields";

/** One line of goods received: the item, how many (or which serial numbers), what each cost, the lot and the bin it needs. */
export function ReceiveLine({ choices, ...line }: LineFieldProps & { choices: { items: readonly Item[]; bins: readonly Bin[] } }) {
  const { t } = useTranslation();
  const { index, row, onChange } = line;
  const item = choices.items.find((one) => one.id === row.itemId);
  return (
    <>
      <ItemField {...line} items={choices.items} />
      <CountField {...line} item={item} />
      <PackField {...line} item={item} />
      <TextField label={t("portal.receive.line.price", { index })} value={row.unitPrice} inputMode="decimal" onChange={(e) => { onChange({ unitPrice: e.target.value }); }} />
      <LotField {...line} item={item} />
      <BinField {...line} bins={choices.bins.filter((bin) => bin.status === "active")} />
    </>
  );
}
