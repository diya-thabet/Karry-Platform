import { SearchX } from "lucide-react";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockAdjustPermission, StockReadPermission, useItems, type BinMove, type Store } from "./api";
import { emptyMoveLine, saysWhere, toMove, useBinMoves, useMoveStock } from "./binMoves";
import { LineList } from "./LineList";
import { useQuantity } from "./money";
import { MoveLine } from "./MoveLine";
import { useBins, useStock, useStore } from "./stockApi";

/** Stock put in another bin, or in one for the first time (C-50): what the store holds and its value stay the same. */
export function BinMovesPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : !store.data || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : (
          <div className="flex max-w-5xl flex-col gap-6">
            <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.binMoves.title", { store: store.data.name })} titleTranslate="no" />
            {can(StockAdjustPermission) && store.data.status === "active" && <MoveStock store={store.data} />}
            <MoveList store={store.data} />
          </div>
        )}
    </FeatureGate>
  );
}

function MoveStock({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const stock = (useStock(store).data ?? []).filter((row) => Number(row.quantity) > 0);
  // An item no longer in use too: what is left of it still lies somewhere.
  const items = (useItems(true).data ?? []).filter((item) => stock.some((row) => row.itemId === item.id));
  const bins = useBins(store).data ?? [];
  const move = useMoveStock(store);
  const [lines, setLines] = useState(() => [emptyMoveLine(0)]);
  const send = () => {
    move.mutate(toMove(lines, items), { onSuccess: () => { toast({ status: "ok", title: t("portal.binMoves.done") }); setLines([emptyMoveLine(0)]); } });
  };
  return (
    <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
      <h2 className="text-lg font-semibold">{t("portal.binMoves.new")}</h2>
      <p className="text-text-muted">{t("portal.binMoves.hint")}</p>
      <LineList lines={lines} empty={emptyMoveLine} onChange={setLines}>
        {(line) => <MoveLine {...line} held={{ items, stock, bins }} />}
      </LineList>
      <div>
        <Button type="submit" disabled={move.isPending || !saysWhere(lines)}>{t("portal.binMoves.submit")}</Button>
      </div>
    </form>
  );
}

function MoveList({ store }: { store: Store }) {
  const { t } = useTranslation();
  const moves = useBinMoves(store).data;
  if (!moves) {
    return <PageSkeleton />;
  }

  return moves.length === 0 ? <EmptyState title={t("portal.binMoves.none")} /> : (
    <ul className="flex flex-col gap-4">{moves.map((move) => <MoveCard key={move.id} move={move} />)}</ul>
  );
}

function MoveCard({ move }: { move: BinMove }) {
  const { i18n } = useTranslation();
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(move.movedAt));
  return (
    <li className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="font-semibold">{day}</h2>
      <ul className="flex flex-col gap-1">{move.lines.map((line, index) => <MovedLine key={index} line={line} />)}</ul>
    </li>
  );
}

function MovedLine({ line }: { line: BinMove["lines"][number] }) {
  const { t } = useTranslation();
  const quantity = useQuantity();
  const batch = [line.lot, ...(line.serials ?? [])].filter(Boolean).join(", ");
  const what = `${line.itemCode}${batch ? ` (${batch})` : ""}: ${quantity(line.quantity)} ${t(`portal.items.unit.${line.unit}`)}`;
  return (
    <li translate="no">
      {line.fromBin ? t("portal.binMoves.moved", { what, from: line.fromBin, to: line.toBin }) : t("portal.binMoves.placed", { what, to: line.toBin })}
    </li>
  );
}
