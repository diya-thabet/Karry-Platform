import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { StockReceivePermission, StockTransferPermission, type Bin, type Store } from "./api";
import { BinField } from "./LineFields";
import { emptyLine } from "./receiveDraft";
import type { Transfer } from "./transferApi";
import { useTransferMoves } from "./transfers";

interface MovesProps {
  store: Store;
  transfer: Transfer;
  /** The bins of the store; undefined while they are not known. */
  bins: readonly Bin[] | undefined;
}

/** What may be done next, by this person and in this store: the sender dispatches or cancels, the receiver receives. */
export function TransferMoves({ store, transfer, bins }: MovesProps) {
  const { can } = useAccess();
  const sends = transfer.status === "prepared" && transfer.fromWarehouseId === store.id && can(StockTransferPermission);
  const receives = transfer.status === "dispatched" && transfer.toWarehouseId === store.id && can(StockReceivePermission);
  return (
    <>
      {sends && <Leaving transfer={transfer} />}
      {receives && bins && <Arriving transfer={transfer} bins={bins.filter((bin) => bin.status === "active")} />}
    </>
  );
}

function Leaving({ transfer }: { transfer: Transfer }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { step } = useTransferMoves(transfer);
  const go = (to: "dispatch" | "cancel", done: string) => { step.mutate(to, { onSuccess: () => { toast({ status: "ok", title: done }); } }); };
  return (
    <section className="flex flex-col gap-3">
      <p className="text-text-muted">{t("portal.transfers.dispatchHint")}</p>
      <div className="flex flex-wrap gap-3">
        <Button type="button" disabled={step.isPending} onClick={() => { go("dispatch", t("portal.transfers.dispatched")); }}>{t("portal.transfers.dispatch")}</Button>
        <Button type="button" variant="secondary" disabled={step.isPending} onClick={() => { go("cancel", t("portal.transfers.cancelled")); }}>{t("portal.transfers.cancel")}</Button>
      </div>
    </section>
  );
}

/** All of it arrived in good condition: a store with bins says where each line is put. */
function Arriving({ transfer, bins }: { transfer: Transfer; bins: readonly Bin[] }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { receive } = useTransferMoves(transfer);
  const [chosen, setChosen] = useState<Readonly<Record<number, string>>>({});
  const onlyBin = bins.length === 1 ? bins[0]?.id : undefined;
  const placed = transfer.lines.map((_, line) => ({ line, binId: chosen[line] ?? onlyBin ?? null }));
  const unplaced = bins.length > 0 && placed.some((one) => !one.binId);
  const send = () => { receive.mutate(placed, { onSuccess: () => { toast({ status: "ok", title: t("portal.receive.done") }); } }); };
  return (
    <form className="flex flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5" noValidate aria-label={t("portal.transfers.receive")} onSubmit={(event) => { event.preventDefault(); send(); }}>
      <p className="text-text-muted">{t("portal.transfers.receiveHint")}</p>
      {bins.length > 0 && transfer.lines.map((line, at) => (
        <fieldset key={at} className="flex flex-col gap-2">
          <legend className="font-medium" translate="no">{`${String(at + 1)}. ${line.itemCode}`}</legend>
          <BinField index={at + 1} bins={bins} row={{ ...emptyLine(at), binId: placed[at]?.binId ?? "" }}
            onChange={({ binId = "" }) => { setChosen((all) => ({ ...all, [at]: binId })); }} />
        </fieldset>
      ))}
      <div><Button type="submit" disabled={receive.isPending || unplaced}>{t("portal.transfers.receive")}</Button></div>
    </form>
  );
}
