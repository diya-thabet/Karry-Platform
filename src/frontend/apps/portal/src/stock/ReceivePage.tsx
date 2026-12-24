import { useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, TextAreaField, TextField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockReceivePermission, takesGoods, useItems, type Store } from "./api";
import { useBins, useStore } from "./stockApi";
import { ReceiptLines } from "./ReceiptLines";
import { emptyDraft, toInput, type ReceiptDraft } from "./receiveDraft";
import { useReceive } from "./useReceive";
import { isSamePaper, useWaitingDeliveries } from "./deliveries";
import { WaitingDeliveries } from "./WaitingDeliveries";

/** Goods that arrived in a store (US-P5-INV-04): the supplier and paper, then a line for each item, lot or serial number. */
export function ReceivePage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReceivePermission) || !takesGoods(store.data)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <ReceiveForm store={store.data} />}
    </FeatureGate>
  );
}

function ReceiveForm({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const navigate = useNavigate();
  const items = useItems(false).data ?? [];
  const bins = useBins(store).data ?? [];
  const receive = useReceive(store);
  const [draft, setDraft] = useState<ReceiptDraft>(emptyDraft);
  const change = (values: Partial<ReceiptDraft>) => { setDraft((current) => ({ ...current, ...values })); };
  const send = () => {
    receive.mutate(toInput(draft, items), {
      onSuccess: () => {
        toast({ status: "ok", title: t("portal.receive.done") });
        void navigate({ to: "/stock/stores/$storeId/stock", params: { storeId: store.id } });
      },
    });
  };

  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.receive.title", { store: store.name })} titleTranslate="no" />
      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
        <Paper draft={draft} onChange={change} />
        <AlreadySigned store={store} draft={draft} />
        <ReceiptLines lines={draft.lines} choices={{ items, bins }} onChange={(lines) => { change({ lines }); }} />
        <div>
          <Button type="submit" disabled={receive.isPending}>{t("portal.receive.submit")}</Button>
        </div>
      </form>
    </div>
  );
}

/** Warns that the goods of this paper were signed for on a tablet: typed here too, they would count twice. */
function AlreadySigned({ store, draft }: { store: Store; draft: ReceiptDraft }) {
  const { t } = useTranslation();
  const same = useWaitingDeliveries(store).some((one) => isSamePaper(one, draft));
  return same && <WaitingDeliveries store={store} text={t("portal.deliveries.alreadySigned")} link={t("portal.deliveries.open")} />;
}

/** Who sent the goods, on which paper, and when they arrived. */
function Paper({ draft, onChange }: { draft: ReceiptDraft; onChange: (values: Partial<ReceiptDraft>) => void }) {
  const { t } = useTranslation();
  return (
    <fieldset className="grid gap-4 md:grid-cols-3">
      <TextField label={t("portal.receive.supplier")} value={draft.supplier} required onChange={(e) => { onChange({ supplier: e.target.value }); }} />
      <TextField label={t("portal.receive.reference")} value={draft.reference} required onChange={(e) => { onChange({ reference: e.target.value }); }} />
      <TextField label={t("portal.receive.receivedOn")} type="date" value={draft.receivedOn} required onChange={(e) => { onChange({ receivedOn: e.target.value }); }} />
      <TextAreaField label={t("portal.receive.note")} value={draft.note} className="md:col-span-3" onChange={(e) => { onChange({ note: e.target.value }); }} />
    </fieldset>
  );
}
