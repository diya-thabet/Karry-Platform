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

/** The next step of a transfer as seen from a store, and who may take it: the sender dispatches, the receiver receives, either settles. */
function nextStep(store: Store, transfer: Transfer) {
  const isSender = transfer.fromWarehouseId === store.id;
  const steps = [
    { step: "leave", when: transfer.status === "prepared" && isSender, permission: StockTransferPermission },
    { step: "arrive", when: transfer.status === "dispatched" && !isSender, permission: StockReceivePermission },
    { step: "settle", when: transfer.status === "disputed", permission: TransfersSettlePermission },
  ] as const;
  return steps.find((one) => one.when);
}

/** What may be done next, by this person and in this store. */
export function TransferMoves({ store, transfer, bins }: MovesProps) {
  const { can } = useAccess();
  const next = nextStep(store, transfer);
  if (!next || !can(next.permission)) {
    return null;
  }

  return next.step === "leave" ? <Leaving transfer={transfer} /> : bins && <WithBins step={next.step} store={store} transfer={transfer} bins={bins.filter((bin) => bin.status === "active")} />;
}

/** The steps that put goods in this store need its bins in use. */
function WithBins({ step, store, transfer, bins }: { step: "arrive" | "settle"; store: Store; transfer: Transfer; bins: readonly Bin[] }) {
  return step === "arrive" ? <ArrivalForm transfer={transfer} bins={bins} /> : <TransferSettle store={store} transfer={transfer} bins={bins} />;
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
