import { Link } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton } from "@karry/ui";
import { useAccess, useEntitlement } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, MultiStoreFeature, StockReadPermission, StockTransferPermission, takesGoods, type Store } from "./api";
import { useStore } from "./stockApi";
import type { Transfer } from "./transferApi";
import { useTransfers } from "./transfers";
import { TransferStatus } from "./TransferStatus";

/** What a store sends to others and gets from them (US-P5-INV-09, US-P5-INV-10). */
export function TransfersPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <Transfers store={store.data} />}
    </FeatureGate>
  );
}

function Transfers({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const mayPrepare = useEntitlement(MultiStoreFeature).included && can(StockTransferPermission) && takesGoods(store);
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />}
        title={t("portal.transfers.title", { store: store.name })}
        titleTranslate="no"
        actions={mayPrepare && <Button asChild><Link to="/stock/stores/$storeId/transfer" params={{ storeId: store.id }}>{t("portal.transfers.new")}</Link></Button>}
      />
      <TransferList store={store} />
    </div>
  );
}

function TransferList({ store }: { store: Store }) {
  const { t } = useTranslation();
  const transfers = useTransfers(store).data;
  if (!transfers) {
    return <PageSkeleton />;
  }

  return transfers.length === 0 ? <EmptyState title={t("portal.transfers.none")} /> : (
    <ul className="flex flex-col gap-4">{transfers.map((one) => <TransferCard key={one.id} transfer={one} store={store} />)}</ul>
  );
}

/** One transfer as this store sees it: to whom, or from whom. */
function TransferCard({ transfer, store }: { transfer: Transfer; store: Store }) {
  const { t, i18n } = useTranslation();
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeZone: "UTC" }).format(new Date(transfer.expectedOn));
  const sent = transfer.fromWarehouseId === store.id;
  return (
    <li className="flex flex-col gap-2 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <div className="flex flex-wrap items-center gap-3">
        <h2 className="font-semibold" translate="no">
          <Link to="/stock/stores/$storeId/transfers/$transferId" params={{ storeId: store.id, transferId: transfer.id }} className="underline">{transfer.number}</Link>
        </h2>
        <TransferStatus transfer={transfer} />
      </div>
      <p translate="no">{sent ? t("portal.transfers.to", { store: transfer.toName }) : t("portal.transfers.from", { store: transfer.fromName })}</p>
      <p className="text-text-muted">{t("portal.transfers.expected", { date: day })}</p>
    </li>
  );
}
