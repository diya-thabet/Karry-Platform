import { SearchX } from "lucide-react";
import { useState } from "react";
import { useAuth } from "@karry/auth";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockApproveOpeningPermission, StockReadPermission, StockReceivePermission, takesGoods, useItems, type Store } from "./api";
import { OpeningCard } from "./OpeningCard";
import { ReceiptLines } from "./ReceiptLines";
import { emptyLine, toLines, type ReceiptLineRow } from "./receiveDraft";
import { useBins, useOpenings, useStore } from "./stockApi";
import { useOpeningMoves } from "./useOpenings";

/** What a store held at the start (US-P5-INV-03): one person submits it, another approves it, and only then it is in the stock. */
export function OpeningsPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <Openings store={store.data} />}
    </FeatureGate>
  );
}

function Openings({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const { user } = useAuth();
  const openings = useOpenings(store).data ?? [];
  const moves = useOpeningMoves(store);
  const mayDecide = can(StockApproveOpeningPermission) && store.status === "active";
  const waiting = openings.some((opening) => opening.status === "submitted");
  const busy = moves.approve.isPending || moves.reject.isPending;
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.openings.title", { store: store.name })} titleTranslate="no" />
      {openings.length === 0 && <EmptyState title={t("portal.openings.none")} />}
      <ul className="flex flex-col gap-4">
        {openings.map((opening) => (
          <OpeningCard
            key={opening.id}
            opening={opening}
            decidable={mayDecide && opening.submittedBy !== user?.subject}
            busy={busy}
            onApprove={() => { moves.approve.mutate(opening.id); }}
            onReject={(reason) => { moves.reject.mutate({ openingId: opening.id, reason }); }}
          />
        ))}
      </ul>
      {can(StockReceivePermission) && takesGoods(store) && !waiting && <SubmitOpening store={store} />}
    </div>
  );
}

/** The lines of a new opening balance, sent for another person to approve. */
function SubmitOpening({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const items = useItems(false).data ?? [];
  const bins = useBins(store).data ?? [];
  const { submit } = useOpeningMoves(store);
  const [lines, setLines] = useState<ReceiptLineRow[]>(() => [emptyLine(0)]);
  const send = () => {
    submit.mutate(toLines(lines, items), { onSuccess: () => { toast({ status: "ok", title: t("portal.openings.submitted") }); setLines([emptyLine(0)]); } });
  };
  return (
    <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
      <h2 className="text-lg font-semibold">{t("portal.openings.new")}</h2>
      <ReceiptLines lines={lines} choices={{ items, bins }} onChange={setLines} />
      <div>
        <Button type="submit" disabled={submit.isPending}>{t("portal.openings.submit")}</Button>
      </div>
    </form>
  );
}
