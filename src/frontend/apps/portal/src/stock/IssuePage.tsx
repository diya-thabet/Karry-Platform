import { useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, SelectField, TextField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockIssuePermission, takesGoods, useItems, type Store } from "./api";
import { emptyIssue, toIssue, type IssueDraft } from "./issueDraft";
import { IssueLine } from "./IssueLine";
import { useIssueMoves, useIssueTargets } from "./issues";
import { LineList } from "./LineList";
import { useBins, useStock, useStore } from "./stockApi";

/** Parts leaving a store for a work order, or for a machine with a reason (US-P5-INV-05). */
export function IssuePage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockIssuePermission) || !takesGoods(store.data)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <IssueForm store={store.data} />}
    </FeatureGate>
  );
}

function IssueForm({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const navigate = useNavigate();
  const stock = (useStock(store).data ?? []).filter((row) => Number(row.quantity) > 0);
  const items = (useItems(false).data ?? []).filter((item) => stock.some((row) => row.itemId === item.id));
  const bins = useBins(store).data ?? [];
  const { issue } = useIssueMoves(store);
  const [draft, setDraft] = useState<IssueDraft>(emptyIssue);
  const change = (values: Partial<IssueDraft>) => { setDraft((current) => ({ ...current, ...values })); };
  const send = () => {
    issue.mutate(toIssue(draft, items), {
      onSuccess: () => {
        toast({ status: "ok", title: t("portal.issues.done") });
        void navigate({ to: "/stock/stores/$storeId/issues", params: { storeId: store.id } });
      },
    });
  };

  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.issues.newTitle", { store: store.name })} titleTranslate="no" />
      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
        <Target draft={draft} onChange={change} />
        <LineList lines={draft.lines} onChange={(lines) => { change({ lines }); }}>
          {(line) => <IssueLine {...line} held={{ items, stock, bins }} />}
        </LineList>
        <div>
          <Button type="submit" disabled={issue.isPending}>{t("portal.issues.submit")}</Button>
        </div>
      </form>
    </div>
  );
}

/** What the parts are for: a work order parts may still go to, or a machine and why. */
function Target({ draft, onChange }: { draft: IssueDraft; onChange: (values: Partial<IssueDraft>) => void }) {
  const { t } = useTranslation();
  const targets = useIssueTargets();
  return (
    <fieldset className="grid gap-4 md:grid-cols-3">
      <SelectField label={t("portal.issues.for")} value={draft.target} onValueChange={(target) => { onChange({ target: target === "machine" ? "machine" : "order" }); }}
        options={(["order", "machine"] as const).map((value) => ({ value, label: t(`portal.issues.for.${value}`) }))} />
      {draft.target === "order"
        ? <SelectField label={t("portal.issues.order")} value={draft.workOrderId} onValueChange={(workOrderId) => { onChange({ workOrderId }); }} options={targets.open} />
        : (
          <>
            <SelectField label={t("portal.issues.machine")} value={draft.assetId} onValueChange={(assetId) => { onChange({ assetId }); }} options={targets.machines} />
            <TextField label={t("portal.issues.reason")} value={draft.reason} required onChange={(e) => { onChange({ reason: e.target.value }); }} />
          </>
        )}
    </fieldset>
  );
}
