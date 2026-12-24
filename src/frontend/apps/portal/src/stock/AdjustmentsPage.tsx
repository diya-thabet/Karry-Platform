import { SearchX } from "lucide-react";
import { useState } from "react";
import { useAuth } from "@karry/auth";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, TextAreaField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { emptyAdjustLine, toAdjustment, type AdjustRow } from "./adjustDraft";
import { AdjustLine } from "./AdjustLine";
import { AdjustmentCard } from "./AdjustmentCard";
import { useAdjustmentMoves, useAdjustments } from "./adjustments";
import { InventoryFeature, StockAdjustPermission, StockApproveAdjustmentPermission, StockReadPermission, takesGoods, useItems, type Store } from "./api";
import { LineList } from "./LineList";
import { useBins, useStock, useStore } from "./stockApi";

/** Corrections of what a store holds (US-P5-INV-07): one person submits them with a reason, another approves them. */
export function AdjustmentsPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <Adjustments store={store.data} />}
    </FeatureGate>
  );
}

function Adjustments({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.adjustments.title", { store: store.name })} titleTranslate="no" />
      <AdjustmentList store={store} />
      {can(StockAdjustPermission) && store.status === "active" && <SubmitAdjustment store={store} />}
    </div>
  );
}

function AdjustmentList({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const { user } = useAuth();
  const adjustments = useAdjustments(store).data;
  const { approve, reject } = useAdjustmentMoves(store);
  const mayDecide = can(StockApproveAdjustmentPermission) && store.status === "active";
  if (!adjustments) {
    return <PageSkeleton />;
  }

  return adjustments.length === 0 ? <EmptyState title={t("portal.adjustments.none")} /> : (
    <ul className="flex flex-col gap-4">
      {adjustments.map((adjustment) => (
        <AdjustmentCard
          key={adjustment.id}
          adjustment={adjustment}
          decidable={mayDecide && adjustment.submittedBy !== user?.subject}
          busy={approve.isPending || reject.isPending}
          onApprove={() => { approve.mutate(adjustment.id); }}
          onReject={(reason) => { reject.mutate({ adjustmentId: adjustment.id, reason }); }}
        />
      ))}
    </ul>
  );
}

const nothing = (): { reason: string; lines: AdjustRow[] } => ({ reason: "", lines: [emptyAdjustLine(0)] });

/** A new correction, sent for another person to approve. */
function SubmitAdjustment({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const items = useItems(true).data ?? [];
  const stock = useStock(store).data ?? [];
  const bins = useBins(store).data ?? [];
  const { submit } = useAdjustmentMoves(store);
  const [draft, setDraft] = useState(nothing);
  const send = () => {
    submit.mutate(toAdjustment(draft, { items, stock }), { onSuccess: () => { toast({ status: "ok", title: t("portal.adjustments.submitted") }); setDraft(nothing()); } });
  };
  return (
    <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
      <h2 className="text-lg font-semibold">{t("portal.adjustments.new")}</h2>
      <TextAreaField label={t("portal.adjustments.reason")} value={draft.reason} required onChange={(e) => { const reason = e.target.value; setDraft((now) => ({ ...now, reason })); }} />
      <LineList lines={draft.lines} empty={emptyAdjustLine} onChange={(lines) => { setDraft((now) => ({ ...now, lines })); }}>
        {(line) => <AdjustLine {...line} held={{ items, stock, bins }} finds={takesGoods(store)} />}
      </LineList>
      <div>
        <Button type="submit" disabled={submit.isPending}>{t("portal.openings.submit")}</Button>
      </div>
    </form>
  );
}
