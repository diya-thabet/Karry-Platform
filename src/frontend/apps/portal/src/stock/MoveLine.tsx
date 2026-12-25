import { useTranslation } from "@karry/i18n";
import { SelectField } from "@karry/ui";
import { lyingWhere, Unplaced, type MoveRow } from "./binMoves";
import { HeldLot, type Held } from "./HeldFields";
import { CountField, ItemField } from "./LineFields";
import { useQuantity } from "./money";

interface MoveLineProps {
  index: number;
  row: MoveRow;
  onChange: (values: Partial<MoveRow>) => void;
  held: Held;
}

/** One line of a move: an item the store holds, where it lies, how many, and the bin it goes to. */
export function MoveLine({ held, ...line }: MoveLineProps) {
  const { t } = useTranslation();
  const { index, row, onChange } = line;
  const item = held.items.find((one) => one.id === row.itemId);
  const stock = held.stock.find((one) => one.itemId === row.itemId);
  const targets = held.bins.filter((bin) => bin.status === "active" && bin.id !== row.binId);
  const from = (binId: string) => { onChange({ binId, ...(binId === row.toBinId ? { toBinId: "" } : {}) }); };
  return (
    <>
      <ItemField {...line} items={held.items} onChange={(values) => { onChange({ ...values, binId: "", toBinId: "" }); }} />
      {item?.sheet.tracking === "lot" && <HeldLot {...line} lots={stock?.lots ?? []} onChange={(values) => { onChange({ ...values, binId: "" }); }} />}
      <FromField {...line} held={held} onChange={from} />
      <CountField {...line} item={item} />
      <SelectField label={t("portal.binMoves.to", { index })} value={row.toBinId} onValueChange={(toBinId) => { onChange({ toBinId }); }}
        options={targets.map((bin) => ({ value: bin.id, label: bin.code }))} />
    </>
  );
}

/** Where it lies now, with how much: a bin, or none yet. */
function FromField({ index, row, held, onChange }: Omit<MoveLineProps, "onChange"> & { onChange: (binId: string) => void }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const places = lyingWhere(held.stock.find((one) => one.itemId === row.itemId), row.lot);
  const options = places.map((place) => ({
    value: place.bin === null ? Unplaced : held.bins.find((bin) => bin.code === place.bin)?.id ?? place.bin,
    label: place.bin === null ? t("portal.binMoves.unplaced", { quantity: quantity(place.quantity) }) : `${place.bin} (${quantity(place.quantity)})`,
  }));
  return <SelectField label={t("portal.binMoves.from", { index })} value={row.binId} onValueChange={onChange} options={options} />;
}
