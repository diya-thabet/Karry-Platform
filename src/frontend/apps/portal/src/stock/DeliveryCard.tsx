import { intlLocale, useTranslation } from "@karry/i18n";
import { useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { StockApproveAdjustmentPermission, StockReceivePermission, takesGoods, type SignedDelivery, type Store } from "./api";
import { CloseForm } from "./CloseForm";
import { useDeliverySettling } from "./deliveries";
import { PriceDelivery, type GoodsChoices } from "./PriceDelivery";
import { SignedLineText } from "./SignedLineText";

interface CardProps { delivery: SignedDelivery; store: Store; choices: GoodsChoices }

/** One delivery signed for on a tablet: who signed for what, and the way to settle it or how it was settled. */
export function DeliveryCard({ delivery, store, choices }: CardProps) {
  const { t, i18n } = useTranslation();
  const moment = (at: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(at));
  return (
    <li className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="font-semibold" translate="no">{t("portal.deliveries.heading", { supplier: delivery.supplier, reference: delivery.reference, date: moment(delivery.signedAt) })}</h2>
      <p translate="no">{t("portal.deliveries.signedBy", { name: delivery.signer.name || "—" })}</p>
      {delivery.note && <p className="text-text-muted" translate="no">{delivery.note}</p>}
      <ul className="flex flex-col gap-1">{delivery.lines.map((line, at) => <li key={at} translate="no"><SignedLineText line={line} held={choices} /></li>)}</ul>
      <Doubts delivery={delivery} />
      {delivery.status === "open"
        ? <Settling delivery={delivery} store={store} choices={choices} />
        : <p className="font-medium">{t(`portal.deliveries.settled.${delivery.status}`, { date: delivery.settledAt ? moment(delivery.settledAt) : "—", reason: delivery.closedFor ?? "" })}</p>}
    </li>
  );
}

/** What to look at before it is priced: a receipt of the same paper, and what was off when it was signed. */
function Doubts({ delivery }: { delivery: SignedDelivery }) {
  const { t } = useTranslation();
  return (
    <>
      {delivery.samePaper.length > 0 && <p role="note" className="rounded-xl bg-warning-soft p-3 font-medium">{t("portal.deliveries.samePaper", { receipts: delivery.samePaper.join(", ") })}</p>}
      {delivery.flags.length > 0 && <ul className="list-disc ps-5 text-text-muted">{delivery.flags.map((flag) => <li key={flag}>{t(`portal.deliveries.flag.${flag}`)}</li>)}</ul>}
    </>
  );
}

/** The two ways to settle it, each for those who may: price it, or close it with a reason. */
function Settling({ delivery, store, choices }: CardProps) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const toast = useToast();
  const { close } = useDeliverySettling(store);
  const texts = { open: t("portal.deliveries.close"), reason: t("portal.deliveries.closeReason"), hint: t("portal.deliveries.closeHint"), confirm: t("portal.deliveries.closeConfirm") };
  return (
    <>
      {can(StockReceivePermission) && takesGoods(store) && <PriceDelivery delivery={delivery} store={store} choices={choices} />}
      {can(StockApproveAdjustmentPermission) && (
        <CloseForm texts={texts} busy={close.isPending}
          onClose={(reason) => { close.mutate({ signedDeliveryId: delivery.id, reason }, { onSuccess: () => { toast({ status: "ok", title: t("portal.deliveries.closed") }); } }); }} />
      )}
    </>
  );
}
