import { useTranslation } from "@karry/i18n";
import type { SignedLine } from "./api";
import type { Held } from "./HeldFields";
import { useQuantity } from "./money";
import { sourceText } from "./unpostedDraft";

/** A signed line in words: the item, how many, then the lot, the serial numbers and the bin in brackets. */
export function SignedLineText({ line, held }: { line: SignedLine; held: Pick<Held, "items" | "bins"> }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const sheet = held.items.find((item) => item.id === line.itemId)?.sheet;
  const unit = line.pack ?? (sheet ? t(`portal.items.unit.${sheet.unit}`) : "");
  return <>{sheet ? `${sheet.code} ${sheet.name}` : t("portal.unposted.unknownItem")}: {quantity(line.quantity ?? 0)} {unit} {sourceText(line, held.bins)}</>;
}
