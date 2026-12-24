import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, SelectField, TextField, useToast } from "@karry/ui";
import type { ReturnLineInput, Store } from "./api";
import type { LineOut } from "./issueDraft";
import { useIssueMoves } from "./issues";
import { useQuantity } from "./money";
import { NoBin } from "./receiveDraft";
import { useBins } from "./stockApi";

interface BackRow {
  quantity: string;
  serials: string[];
  binId: string;
}

const nothing: BackRow = { quantity: "", serials: [], binId: NoBin };

/** The line as the API takes it, or none when nothing of it comes back. */
function backOf(line: LineOut, row: BackRow): ReturnLineInput | null {
  const quantity = line.tracked ? String(row.serials.length) : row.quantity.trim().replace(",", ".");
  return quantity === "" || quantity === "0" ? null : { line: line.line, quantity, serials: line.tracked ? row.serials : null, binId: row.binId === NoBin ? null : row.binId };
}

interface FormProps {
  store: Store;
  issueId: string;
  /** The lines with something still out. */
  lines: readonly LineOut[];
  onDone: () => void;
}

/** Parts of one issue that were not used and come back to the store (US-P5-INV-06): how many of each line, or which serial numbers. */
export function ReturnForm({ store, issueId, lines, onDone }: FormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const { giveBack } = useIssueMoves(store);
  const [rows, setRows] = useState<Record<number, BackRow>>({});
  const back = lines.map((line) => backOf(line, rows[line.line] ?? nothing)).filter((line) => line !== null);
  const send = () => {
    giveBack.mutate({ issueId, lines: back }, { onSuccess: () => { toast({ status: "ok", title: t("portal.issues.returned") }); onDone(); } });
  };
  return (
    <form className="flex flex-col gap-4" noValidate aria-label={t("portal.issues.return")} onSubmit={(event) => { event.preventDefault(); send(); }}>
      {lines.map((line) => (
        <BackLine key={line.line} line={line} row={rows[line.line] ?? nothing} store={store}
          onChange={(values) => { setRows((all) => ({ ...all, [line.line]: { ...(all[line.line] ?? nothing), ...values } })); }} />
      ))}
      <div className="flex flex-wrap gap-3">
        <Button type="submit" disabled={giveBack.isPending || back.length === 0}>{t("portal.issues.takeBack")}</Button>
        <Button type="button" variant="secondary" onClick={onDone}>{t("portal.issues.cancel")}</Button>
      </div>
    </form>
  );
}

interface BackProps {
  line: LineOut;
  row: BackRow;
  store: Store;
  onChange: (values: Partial<BackRow>) => void;
}

function BackLine({ line, row, store, onChange }: BackProps) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const bins = (useBins(store).data ?? []).filter((bin) => bin.status === "active");
  const name = { index: line.line + 1, item: line.itemCode, out: quantity(line.out) };
  const toggle = (serial: string, on: boolean) => { onChange({ serials: line.serialsOut.filter((one) => (one === serial ? on : row.serials.includes(one))) }); };
  return (
    <div className="flex flex-wrap items-end gap-3">
      {line.tracked ? (
        <fieldset className="flex flex-wrap gap-4">
          <legend className="font-medium">{t("portal.issues.backSerials", name)}</legend>
          {line.serialsOut.map((serial) => (
            <Checkbox key={serial} label={serial} checked={row.serials.includes(serial)} onChange={(event) => { toggle(serial, event.currentTarget.checked); }} />
          ))}
        </fieldset>
      ) : (
        <TextField label={t("portal.issues.backQuantity", name)} value={row.quantity} inputMode="decimal" onChange={(e) => { onChange({ quantity: e.target.value }); }} />
      )}
      {bins.length > 0 && (
        <SelectField label={t("portal.issues.backBin", name)} value={row.binId} onValueChange={(binId) => { onChange({ binId }); }}
          options={[{ value: NoBin, label: t("portal.issues.noBin") }, ...bins.map((bin) => ({ value: bin.id, label: bin.code }))]} />
      )}
    </div>
  );
}
