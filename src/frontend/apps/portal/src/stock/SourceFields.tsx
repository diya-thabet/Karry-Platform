import { useTranslation } from "@karry/i18n";
import { SelectField, TextAreaField } from "@karry/ui";
import type { Bin, Item, SignedLine, StockRow } from "./api";
import { serialsOf } from "./receiveDraft";
import { binChoices, lotChoices, type Source } from "./unpostedDraft";

interface FieldProps {
  /** The line's place on the issue, from 1. */
  index: number;
  signed: Source;
  source: Source;
  onChange: (values: Partial<Source>) => void;
}

/** Where the parts of one signed line really came from: its lot or serial numbers, and its bin. What and how many stay as signed. */
export function SourceFields({ line, item, row, bins, ...fields }: FieldProps & { line: SignedLine; item: Item | undefined; row: StockRow | undefined; bins: readonly Bin[] }) {
  const { t } = useTranslation();
  const { index, signed, source, onChange } = fields;
  const tracking = item?.sheet.tracking ?? trackingOf(line);
  const choices = binChoices(bins, row, { lot: source.lot, signed: signed.binId });
  return (
    <div className="flex flex-wrap items-end gap-3">
      {tracking === "lot" && <SelectField label={t("portal.receive.line.lot", { index })} value={source.lot} onValueChange={(lot) => { onChange({ lot }); }} options={lotChoices(row, signed.lot)} />}
      {tracking === "serial" && (
        <TextAreaField label={t("portal.receive.line.serials", { index, count: serialsOf(source.serials).length })} value={source.serials} onChange={(event) => { onChange({ serials: event.target.value }); }} />
      )}
      {choices.length > 0 && <SelectField label={t("portal.receive.line.bin", { index })} value={source.binId} onValueChange={(binId) => { onChange({ binId }); }} options={choices} />}
    </div>
  );
}

/** How an item the person may not look up is followed, as far as the signed line tells. */
function trackingOf(line: SignedLine): string {
  if (line.lot) {
    return "lot";
  }

  return line.serials?.length ? "serial" : "none";
}
