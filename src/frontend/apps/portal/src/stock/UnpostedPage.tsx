import { SearchX } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader, PageSkeleton } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockReadPermission, useItems, type Store } from "./api";
import { useTargetName } from "./issues";
import { useBins, useStock, useStore } from "./stockApi";
import { useWaitingDeliveries } from "./deliveries";
import { useUnposted } from "./unposted";
import { UnpostedCard } from "./UnpostedCard";
import { WaitingDeliveries } from "./WaitingDeliveries";

/** The issues signed on a tablet that the stock could not post: each is settled once by a person (US-P5-INV-05 AC4, ADR-0059 §5). */
export function UnpostedPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : (
          <div className="flex max-w-5xl flex-col gap-6">
            <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.unposted.title", { store: store.data.name })} titleTranslate="no">
              <p className="text-text-muted">{t("portal.unposted.intro")}</p>
            </PageHeader>
            <PriceFirst store={store.data} />
            <UnpostedList store={store.data} />
          </div>
        )}
    </FeatureGate>
  );
}

/** Parts can be given from goods that are not priced yet: pricing them is often all an issue waits for. */
function PriceFirst({ store }: { store: Store }) {
  const { t } = useTranslation();
  const count = useWaitingDeliveries(store).length;
  return count > 0 && <WaitingDeliveries store={store} text={t("portal.deliveries.priceFirst")} link={t("portal.deliveries.openCount", { count })} />;
}

function UnpostedList({ store }: { store: Store }) {
  const { t } = useTranslation();
  const unposted = useUnposted(store).data;
  const held = { items: useItems(true).data ?? [], stock: useStock(store).data ?? [], bins: useBins(store).data ?? [] };
  const nameOf = useTargetName();
  if (!unposted) {
    return <PageSkeleton />;
  }

  return unposted.length === 0 ? <EmptyState title={t("portal.unposted.none")} /> : (
    <ul className="flex flex-col gap-4">
      {unposted.map((one) => <UnpostedCard key={one.id} unposted={one} store={store} held={held} target={nameOf({ workOrderId: one.workOrderId ?? null, assetId: one.assetId ?? "" })} />)}
    </ul>
  );
}
