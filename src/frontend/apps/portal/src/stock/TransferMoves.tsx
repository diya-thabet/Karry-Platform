import { useTranslation } from "@karry/i18n";
import { Button, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { StockReceivePermission, StockTransferPermission, TransfersSettlePermission, type Bin, type Store } from "./api";
import { ArrivalForm } from "./ArrivalForm";
import type { Transfer } from "./transferApi";
import { useTransferMoves } from "./transfers";
import { TransferSettle } from "./TransferSettle";

interface MovesProps {
  store: Store;
  transfer: Transfer;
  /** The bins of the store; undefined while they are not known. */
  bins: readonly Bin[] | undefined;
}

/** What may be done next, by this person and in this store: the sender dispatches or cancels, the receiver receives, and the differences are settled from either. */
export function TransferMoves({ store, transfer, bins }: MovesProps) {
  const { can } = useAccess();
  const sends = transfer.status === "prepared" && transfer.fromWarehouseId === store.id && can(StockTransferPermission);
  const receives = transfer.status === "dispatched" && transfer.toWarehouseId === store.id && can(StockReceivePermission);
  const inUse = bins?.filter((bin) => bin.status === "active");
  return (
    <>
      {sends && <Leaving transfer={transfer} />}
      {receives && inUse && <ArrivalForm transfer={transfer} bins={inUse} />}
      {transfer.status === "disputed" && can(TransfersSettlePermission) && inUse && <TransferSettle store={store} transfer={transfer} bins={inUse} />}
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
