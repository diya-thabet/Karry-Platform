import { SearchX } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader, PageSkeleton } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockReadPermission, useItems, type Store } from "./api";
import { useSignedDeliveries } from "./deliveries";
import { DeliveryCard } from "./DeliveryCard";
import { useBins, useStore } from "./stockApi";

/** The goods signed for on a store tablet: each counts in the stock once it is priced (US-P5-INV-04, ADR-0059 §11). */
export function DeliveriesPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : (
          <div className="flex max-w-5xl flex-col gap-6">
            <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.deliveries.title", { store: store.data.name })} titleTranslate="no">
              <p className="text-text-muted">{t("portal.deliveries.intro")}</p>
            </PageHeader>
            <DeliveryList store={store.data} />
          </div>
        )}
    </FeatureGate>
  );
}

function DeliveryList({ store }: { store: Store }) {
  const { t } = useTranslation();
  const deliveries = useSignedDeliveries(store).data;
  const choices = { items: useItems(true).data ?? [], bins: useBins(store).data ?? [] };
  if (!deliveries) {
    return <PageSkeleton />;
  }

  return deliveries.length === 0 ? <EmptyState title={t("portal.deliveries.none")} /> : (
    <ul className="flex flex-col gap-4">{deliveries.map((one) => <DeliveryCard key={one.id} delivery={one} store={store} choices={choices} />)}</ul>
  );
}
