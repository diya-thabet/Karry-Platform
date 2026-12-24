import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, useToast } from "@karry/ui";
import type { Bin } from "./api";
import { isComplete, nothingFound, toReceipt, type ExtraRow, type FoundLine } from "./arrivalDraft";
import { ExtraFields } from "./ExtraFields";
import { FoundFields } from "./FoundFields";
import { BinField } from "./LineFields";
import { emptyLine } from "./receiveDraft";
import type { Transfer } from "./transferApi";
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
  const complete = transfer.lines.every((line, at) => isComplete(line, extra ? found[at] ?? nothingFound : { ...nothingFound, binId: found[at]?.binId ?? "" }, bins.length > 0));
  const send = () => { receive.mutate(toReceipt(transfer, found, extra), { onSuccess: () => { toast({ status: "ok", title: t("portal.receive.done") }); } }); };
  return (
    <form className="flex flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5" noValidate aria-label={t("portal.transfers.receive")} onSubmit={(event) => { event.preventDefault(); send(); }}>
      <p className="text-text-muted">{t("portal.transfers.receiveHint")}</p>
      <Checkbox label={t("portal.transfers.differs")} checked={extra !== null} onChange={(event) => { setExtra(event.target.checked ? [] : null); }} />
      {(bins.length > 0 || extra) && transfer.lines.map((line, at) => (
        <fieldset key={at} className="flex flex-col gap-2">
          <legend className="font-medium" translate="no">{`${String(at + 1)}. ${line.itemCode}`}</legend>
          <BinField index={at + 1} bins={bins} row={{ ...emptyLine(at), binId: found[at]?.binId ?? "" }} onChange={({ binId = "" }) => { change(at, { binId }); }} />
          {extra && <FoundFields index={at + 1} line={line} found={found[at] ?? nothingFound} onChange={(values) => { change(at, values); }} />}
        </fieldset>
      ))}
      {extra && <ExtraFields rows={extra} onChange={setExtra} />}
      <div><Button type="submit" disabled={receive.isPending || !complete}>{t("portal.transfers.receive")}</Button></div>
    </form>
  );
}
