import { useTranslation } from "@karry/i18n";
import { SelectField, TextField } from "@karry/ui";
import type { FoundLine, PieceState } from "./arrivalDraft";
import type { TransferLine } from "./transferApi";

interface FoundFieldsProps {
  /** The line's place on the transfer, from 1. */
  index: number;
  line: TransferLine;
  found: FoundLine;
  onChange: (values: Partial<FoundLine>) => void;
}

const states = ["good", "damaged", "missing"] as const;

/** What of a line is damaged or missing: each piece with a serial number on its own, anything else by quantity. */
export function FoundFields({ index, line, found, onChange }: FoundFieldsProps) {
  const { t } = useTranslation();
  return (
    <div className="flex flex-wrap items-end gap-3">
      {line.serials.length === 0
        ? (["damaged", "missing"] as const).map((state) => (
          <TextField key={state} label={t(`portal.transfers.count.${state}`, { index })} value={found[state]} inputMode="decimal" onChange={(event) => { onChange({ [state]: event.target.value }); }} />
        ))
        : line.serials.map((serial) => (
          <SelectField key={serial} label={t("portal.transfers.piece", { serial })} value={found.pieces[serial] ?? "good"}
            onValueChange={(state) => { onChange({ pieces: { ...found.pieces, [serial]: state as PieceState } }); }}
            options={states.map((state) => ({ value: state, label: t(`portal.transfers.found.${state}`) }))} />
        ))}
    </div>
  );
}
