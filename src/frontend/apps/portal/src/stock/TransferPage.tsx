import { SearchX } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader, PageSkeleton } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockReadPermission, type Bin, type Store } from "./api";
import { useMoney, useQuantity } from "./money";
import { useBins, useStore } from "./stockApi";
import type { Transfer } from "./transferApi";
import { LineFindings, TransferFindings } from "./TransferFindings";
import { TransferMoves } from "./TransferMoves";
import { useTransfer } from "./transfers";
import { TransferStatus } from "./TransferStatus";
import { sourceText } from "./unpostedDraft";

/** One transfer, seen from one of its two stores: which of them decides what may be done here. */
export function TransferPage({ storeId, transferId }: { storeId: string; transferId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  const transfer = useTransfer(transferId);
  const isOf = [transfer.data?.fromWarehouseId, transfer.data?.toWarehouseId].includes(storeId);
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending || transfer.isLoading ? <PageSkeleton /> : !store.data || !transfer.data || !isOf || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : <OneTransfer store={store.data} transfer={transfer.data} />}
    </FeatureGate>
  );
}

function OneTransfer({ store, transfer }: { store: Store; transfer: Transfer }) {
  const { t } = useTranslation();
  const money = useMoney();
  const bins = useBins(store).data;
  const isSender = transfer.fromWarehouseId === store.id;
  return (
    <div className="flex max-w-5xl flex-col gap-6">
      <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.transfers.one", { number: transfer.number })} titleTranslate="no">
        <TransferStatus transfer={transfer} />
      </PageHeader>
      <Journey transfer={transfer} />
      <section className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
        <h2 className="font-semibold">{t("portal.transfers.goods")}</h2>
        <Goods transfer={transfer} bins={isSender ? bins ?? [] : []} />
        <TransferFindings transfer={transfer} />
        {transfer.total !== undefined && transfer.total !== null && <p>{t("portal.issues.total", { total: money(transfer.total, transfer.currency) })}</p>}
      </section>
      <TransferMoves store={store} transfer={transfer} bins={bins} />
    </div>
  );
}

/** Each line in words; the bin is the one it leaves, which only the sender's bins can name. */
function Goods({ transfer, bins }: { transfer: Transfer; bins: readonly Bin[] }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  return (
    <ul className="flex flex-col gap-1">
      {transfer.lines.map((line, at) => (
        <li key={at} translate="no">{line.itemCode}: {quantity(line.quantity)} {t(`portal.items.unit.${line.unit}`)} {sourceText(line, bins)}<LineFindings line={line} /></li>
      ))}
    </ul>
  );
}

/** From where to where, with whom, and what has happened so far. */
function Journey({ transfer }: { transfer: Transfer }) {
  const { t, i18n } = useTranslation();
  const format = (at: string, options: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", ...options }).format(new Date(at));
  const said = [
    [t("portal.transfers.sender"), transfer.fromName],
    [t("portal.transfers.destination"), transfer.toName],
    [t("portal.transfers.expectedOn"), format(transfer.expectedOn, { timeZone: "UTC" })],
    ...(["carrier", "vehicle", "driver"] as const).map((field) => [t(`portal.transfers.${field}`), transfer[field]] as const),
    ...(["prepared", "dispatched", "received", "cancelled"] as const).map((step) => {
      const at = transfer[`${step}At`];
      return [t(`portal.transfers.at.${step}`), at ? format(at, { timeStyle: "short" }) : null] as const;
    }),
    [t("portal.receive.note"), transfer.note],
  ] as const;
  return (
    <dl className="grid gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 md:grid-cols-3">
      {said.filter(([, value]) => value).map(([name, value]) => (
        <div key={name}>
          <dt className="text-text-muted">{name}</dt>
          <dd className="font-medium" translate="no">{value}</dd>
        </div>
      ))}
    </dl>
  );
}
