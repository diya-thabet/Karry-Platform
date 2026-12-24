import { Link } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockIssuePermission, StockReadPermission, StockReceivePermission, takesGoods } from "./api";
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
              actions={(
                <div className="flex flex-wrap gap-3">
                  <Button asChild variant="secondary">
                    <Link to="/stock/stores/$storeId/openings" params={{ storeId }}>{t("portal.openings.open")}</Link>
                  </Button>
                  <Button asChild variant="secondary">
                    <Link to="/stock/stores/$storeId/issues" params={{ storeId }}>{t("portal.issues.open")}</Link>
                  </Button>
                  {can(StockIssuePermission) && takesGoods(store.data) && (
                    <Button asChild variant="secondary">
                      <Link to="/stock/stores/$storeId/issue" params={{ storeId }}>{t("portal.issues.new")}</Link>
                    </Button>
                  )}
                  {can(StockReceivePermission) && takesGoods(store.data) && (
                    <Button asChild>
                      <Link to="/stock/stores/$storeId/receive" params={{ storeId }}>{t("portal.receive.open")}</Link>
                    </Button>
                  )}
                </div>
              )}
            />
            <StockTable rows={stock.data ?? []} loading={stock.isPending && stock.fetchStatus !== "idle"} />
          </div>
        )}
    </FeatureGate>
  );
}
