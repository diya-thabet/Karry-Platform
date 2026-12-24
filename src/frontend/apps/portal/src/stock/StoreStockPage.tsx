import { SearchX } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader, PageSkeleton } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockReadPermission } from "./api";
import { StoreActions } from "./StoreActions";
import { useStock, useStore } from "./stockApi";
import { StockTable } from "./StockTable";

/** What a store holds (US-P5-INV-08): quantity, weighted average cost and value of each item, and where it is put. */
export function StoreStockPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  const stock = useStock({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : (
          <div className="flex flex-col gap-4">
            <PageHeader
              breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />}
              title={t("portal.storeStock.heading", { store: store.data.name })}
              titleTranslate="no"
              actions={<StoreActions store={store.data} />}
            />
            <StockTable rows={stock.data ?? []} loading={stock.isPending && stock.fetchStatus !== "idle"} />
          </div>
        )}
    </FeatureGate>
  );
}
