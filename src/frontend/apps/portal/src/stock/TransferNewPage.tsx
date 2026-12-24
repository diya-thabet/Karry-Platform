import { useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, SelectField, TextAreaField, TextField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MultiStoreFeature, StockTransferPermission, takesGoods, type Store } from "./api";
import { IssueLine } from "./IssueLine";
import { LineList } from "./LineList";
import { emptyLine, today } from "./receiveDraft";
import { useStore } from "./stockApi";
import { emptyTransfer, toTransfer, type TransferDraft } from "./transferDraft";
import { useDestinations, usePrepareTransfer } from "./transfers";
import { useHeld } from "./useHeld";

/** Goods to be sent to another store (US-P5-INV-09): prepared here, and out of the stock once they are dispatched. */
export function TransferNewPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={MultiStoreFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockTransferPermission) || !takesGoods(store.data)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <TransferForm store={store.data} />}
    </FeatureGate>
  );
}

function TransferForm({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const navigate = useNavigate();
  const held = useHeld(store);
  const prepare = usePrepareTransfer();
  const [draft, setDraft] = useState<TransferDraft>(emptyTransfer);
  const change = (values: Partial<TransferDraft>) => { setDraft((current) => ({ ...current, ...values })); };
  const send = () => {
    prepare.mutate(toTransfer(store, draft, held.items), {
      onSuccess: (made) => {
        toast({ status: "ok", title: t("portal.transfers.prepared") });
        void navigate(made
          ? { to: "/stock/stores/$storeId/transfers/$transferId", params: { storeId: store.id, transferId: made.id } }
          : { to: "/stock/stores/$storeId/transfers", params: { storeId: store.id } });
      },
    });
  };

  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.transfers.newTitle", { store: store.name })} titleTranslate="no">
        <p className="text-text-muted">{t("portal.transfers.newHint")}</p>
      </PageHeader>
      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
        <Journey store={store} draft={draft} onChange={change} />
        <LineList lines={draft.lines} empty={emptyLine} onChange={(lines) => { change({ lines }); }}>
          {(line) => <IssueLine {...line} held={held} />}
        </LineList>
        <div>
          <Button type="submit" disabled={prepare.isPending || draft.toWarehouseId === ""}>{t("portal.transfers.prepare")}</Button>
        </div>
      </form>
    </div>
  );
}

/** Where the goods go, when they should arrive, and who takes them there. */
function Journey({ store, draft, onChange }: { store: Store; draft: TransferDraft; onChange: (values: Partial<TransferDraft>) => void }) {
  const { t } = useTranslation();
  const destinations = useDestinations(store).data ?? [];
  return (
    <fieldset className="grid gap-4 md:grid-cols-3">
      <SelectField label={t("portal.transfers.destination")} value={draft.toWarehouseId} onValueChange={(toWarehouseId) => { onChange({ toWarehouseId }); }}
        options={destinations.map((one) => ({ value: one.id, label: `${one.name} — ${one.siteName}` }))} />
      <TextField label={t("portal.transfers.expectedOn")} type="date" min={today()} value={draft.expectedOn} required onChange={(e) => { onChange({ expectedOn: e.target.value }); }} />
      {(["carrier", "vehicle", "driver"] as const).map((field) => (
        <TextField key={field} label={t(`portal.transfers.${field}`)} value={draft[field]} onChange={(e) => { onChange({ [field]: e.target.value }); }} />
      ))}
      <TextAreaField label={t("portal.receive.note")} value={draft.note} className="md:col-span-3" onChange={(e) => { onChange({ note: e.target.value }); }} />
    </fieldset>
  );
}
