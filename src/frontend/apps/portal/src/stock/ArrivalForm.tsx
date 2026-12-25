import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, useToast } from "@karry/ui";
import type { Bin } from "./api";
import { allComplete, nothingFound, toReceipt, type ExtraRow, type FoundLine } from "./arrivalDraft";
import { ExtraFields } from "./ExtraFields";
import { FoundFields } from "./FoundFields";
import { BinField } from "./LineFields";
import { emptyLine } from "./receiveDraft";
import type { Transfer, TransferLine } from "./transferApi";
import { useTransferMoves } from "./transfers";

/** Receives a transfer: where each line is put, and what of it is missing, damaged or extra when not all is well. */
export function ArrivalForm({ transfer, bins }: { transfer: Transfer; bins: readonly Bin[] }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { receive } = useTransferMoves(transfer);
  const onlyBin = bins.length === 1 ? bins[0]?.id ?? "" : "";
  const [found, setFound] = useState<readonly FoundLine[]>(() => transfer.lines.map(() => ({ ...nothingFound, binId: onlyBin })));
  const [extra, setExtra] = useState<readonly ExtraRow[] | null>(null);
  const change = (at: number, values: Partial<FoundLine>) => { setFound((all) => all.map((one, place) => (place === at ? { ...one, ...values } : one))); };
  const complete = allComplete(transfer, found, { differs: extra !== null, hasBins: bins.length > 0 });
  const send = () => { receive.mutate(toReceipt(transfer, found, extra), { onSuccess: () => { toast({ status: "ok", title: t("portal.receive.done") }); } }); };
  return (
    <form className="flex flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5" noValidate aria-label={t("portal.transfers.receive")} onSubmit={(event) => { event.preventDefault(); send(); }}>
      <p className="text-text-muted">{t("portal.transfers.receiveHint")}</p>
      <Checkbox label={t("portal.transfers.differs")} checked={extra !== null} onChange={(event) => { setExtra(event.target.checked ? [] : null); }} />
      {(bins.length > 0 || extra) && transfer.lines.map((line, at) => (
        <ArrivingLine key={at} at={at} line={line} found={found[at] ?? nothingFound} bins={bins} differs={extra !== null} onChange={(values) => { change(at, values); }} />
      ))}
      {extra && <ExtraFields rows={extra} onChange={setExtra} />}
      <div><Button type="submit" disabled={receive.isPending || !complete}>{t("portal.transfers.receive")}</Button></div>
    </form>
  );
}

interface ArrivingLineProps {
  at: number;
  line: TransferLine;
  found: FoundLine;
  bins: readonly Bin[];
  differs: boolean;
  onChange: (values: Partial<FoundLine>) => void;
}

/** Where one line is put, and what was found of it when not all is well. */
function ArrivingLine({ at, line, found, bins, differs, onChange }: ArrivingLineProps) {
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="font-medium" translate="no">{`${String(at + 1)}. ${line.itemCode}`}</legend>
      <BinField index={at + 1} bins={bins} row={{ ...emptyLine(at), binId: found.binId }} onChange={({ binId = "" }) => { onChange({ binId }); }} />
      {differs && <FoundFields index={at + 1} line={line} found={found} onChange={onChange} />}
    </fieldset>
  );
}
