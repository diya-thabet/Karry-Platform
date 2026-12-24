import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, SelectField, TextAreaField, TextField, useToast } from "@karry/ui";
import type { Bin, Store } from "./api";
import { CloseForm } from "./CloseForm";
import { BinField } from "./LineFields";
import { emptyLine } from "./receiveDraft";
import { canSettle, outcomesIn, takesBin, toSettlement, wholeOf, type Outcome, type SettleDraft } from "./settleDraft";
import type { Transfer, TransferLine } from "./transferApi";
import { useTransferMoves } from "./transfers";

interface TransferSettleProps {
  store: Store;
  transfer: Transfer;
  bins: readonly Bin[];
}

/** What is still missing, damaged or extra of a transfer, each settled on its own by someone who signed neither side. */
export function TransferSettle({ store, transfer, bins }: TransferSettleProps) {
  const { t } = useTranslation();
  const extraOpen = transfer.extra.length > 0 && transfer.settlements.every((one) => one.line !== null && one.line !== undefined);
  return (
    <section className="flex flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="font-semibold">{t("portal.transfers.settle.title")}</h2>
      <p className="text-text-muted">{t("portal.transfers.settle.hint")}</p>
      {transfer.lines.map((line, at) => Number(line.open) > 0 && (
        <SettleLine key={`${String(at)}-${String(line.open)}`} at={at} line={line} transfer={transfer} bins={bins} outcomes={outcomesIn(store, transfer)} />
      ))}
      {extraOpen && <CloseExtra transfer={transfer} />}
    </section>
  );
}

function SettleLine({ at, line, transfer, bins, outcomes }: { at: number; line: TransferLine; transfer: Transfer; bins: readonly Bin[]; outcomes: readonly Outcome[] }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { settle } = useTransferMoves(transfer);
  const [draft, setDraft] = useState(() => wholeOf(line));
  const change = (values: Partial<SettleDraft>) => { setDraft((before) => ({ ...before, ...values })); };
  const index = at + 1;
  const send = () => { settle.mutate(toSettlement(at, line, draft), { onSuccess: () => { toast({ status: "ok", title: t("portal.transfers.settle.done") }); } }); };
  return (
    <form className="flex flex-col gap-3" noValidate aria-label={t("portal.transfers.settle.line", { index, code: line.itemCode })} onSubmit={(event) => { event.preventDefault(); send(); }}>
      <h3 className="font-medium" translate="no">{`${String(index)}. ${line.itemCode}`}</h3>
      <SelectField label={t("portal.transfers.settle.outcome", { index })} value={draft.outcome} onValueChange={(outcome) => { change({ outcome: outcome as Outcome }); }}
        options={outcomes.map((outcome) => ({ value: outcome, label: t(`portal.transfers.outcome.${outcome}`) }))} />
      <HowMany index={index} line={line} draft={draft} onChange={change} />
      {takesBin(draft) && <BinField index={index} bins={bins} row={{ ...emptyLine(at), binId: draft.binId }} onChange={({ binId = "" }) => { change({ binId }); }} />}
      <TextAreaField label={t("portal.transfers.settle.reason", { index })} value={draft.reason} maxLength={500} required onChange={(event) => { change({ reason: event.target.value }); }} />
      <div><Button type="submit" disabled={settle.isPending || !canSettle(line, draft, bins.length > 0)}>{t("portal.transfers.settle.confirm")}</Button></div>
    </form>
  );
}

/** Which pieces, or how much of it. */
function HowMany({ index, line, draft, onChange }: { index: number; line: TransferLine; draft: SettleDraft; onChange: (values: Partial<SettleDraft>) => void }) {
  const { t } = useTranslation();
  if (line.openSerials.length === 0) {
    return <TextField label={t("portal.receive.line.quantity", { index })} value={draft.quantity} inputMode="decimal" onChange={(event) => { onChange({ quantity: event.target.value }); }} />;
  }

  return (
    <div className="flex flex-wrap gap-4">
      {line.openSerials.map((serial) => (
        <Checkbox key={serial} label={<span translate="no">{serial}</span>} checked={draft.serials.includes(serial)}
          onChange={(event) => { onChange({ serials: event.target.checked ? [...draft.serials, serial] : draft.serials.filter((one) => one !== serial) }); }} />
      ))}
    </div>
  );
}

/** The extra goods were looked into: they enter no stock by this. */
function CloseExtra({ transfer }: { transfer: Transfer }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { settle } = useTransferMoves(transfer);
  const texts = { open: t("portal.transfers.extra.close"), reason: t("portal.transfers.extra.reason"), hint: t("portal.transfers.extra.hint"), confirm: t("portal.transfers.extra.confirm") };
  const close = (reason: string) => {
    settle.mutate({ line: null, outcome: "extra-closed", quantity: 0, serials: null, binId: null, reason }, { onSuccess: () => { toast({ status: "ok", title: t("portal.transfers.settle.done") }); } });
  };
  return <CloseForm texts={texts} busy={settle.isPending} onClose={close} />;
}
