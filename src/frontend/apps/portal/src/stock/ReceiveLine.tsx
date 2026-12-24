import { useTranslation } from "@karry/i18n";
import { SelectField, TextField } from "@karry/ui";
import type { Bin, Item } from "./api";
import { CountFields, ItemField, type LineFieldProps } from "./LineFields";

/** One line of goods received: the item, how many (or which serial numbers), what each cost, the lot and the bin it needs. */
export function ReceiveLine({ choices, ...line }: LineFieldProps & { choices: { items: readonly Item[]; bins: readonly Bin[] } }) {
  const { t } = useTranslation();
  const { index, row, onChange } = line;
  const item = choices.items.find((one) => one.id === row.itemId);
  const bins = choices.bins.filter((bin) => bin.status === "active");
  return (
    <>
      <ItemField {...line} items={choices.items} />
      <CountFields {...line} item={item} />
      <TextField label={t("portal.receive.line.price", { index })} value={row.unitPrice} inputMode="decimal" onChange={(e) => { onChange({ unitPrice: e.target.value }); }} />
      {item?.sheet.tracking === "lot" && <TextField label={t("portal.receive.line.lot", { index })} value={row.lot} onChange={(e) => { onChange({ lot: e.target.value }); }} />}
      {bins.length > 0 && (
        <SelectField
          label={t("portal.receive.line.bin", { index })}
          value={row.binId}
          onValueChange={(binId) => { onChange({ binId }); }}
          options={bins.map((bin) => ({ value: bin.id, label: bin.code }))}
        />
      )}
    </>
  );
}
