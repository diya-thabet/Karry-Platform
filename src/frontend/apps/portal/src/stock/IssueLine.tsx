import { HeldFields, type Held } from "./HeldFields";
import { PackField, type LineFieldProps } from "./LineFields";

/** One line of parts leaving: what the store holds, in the item's unit or in one of its packs. */
export function IssueLine({ held, ...line }: LineFieldProps & { held: Held }) {
  return (
    <>
      <HeldFields {...line} held={held} />
      <PackField {...line} item={held.items.find((one) => one.id === line.row.itemId)} />
    </>
  );
}
