import { SearchX } from "lucide-react";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, SelectField, TextField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { InventoryFeature, StockIssuePermission, StockReadPermission, useItems, type Bin, type Item, type Store, type WornParts } from "./api";
import { useIssueTargets, useTargetName } from "./issues";
import { BinField, CountField, ItemField, LotField } from "./LineFields";
import { LineList } from "./LineList";
import { useQuantity } from "./money";
import { useBins, useStore } from "./stockApi";
import { TargetFields } from "./TargetFields";
import { emptyWorn, emptyWornLine, toWorn, useTakeWorn, useWornParts, wornConditions, type WornDraft, type WornRow } from "./wornParts";

/** Worn parts taken off machines (US-P5-INV-06, ADR-0058 §7): kept in a quarantine store at no value, to refurbish or to scrap. */
export function WornPartsPage({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const store = useStore({ id: storeId });
  return (
    <FeatureGate feature={InventoryFeature}>
      {store.isPending ? <PageSkeleton /> : store.data?.kind !== "quarantine" || !can(StockReadPermission)
        ? <EmptyState icon={SearchX} title={t("portal.notFound")} />
        : (
          <div className="flex max-w-5xl flex-col gap-6">
            <PageHeader breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />} title={t("portal.worn.title", { store: store.data.name })} titleTranslate="no" />
            {can(StockIssuePermission) && store.data.status === "active" && <TakeWorn store={store.data} />}
            <WornList store={store.data} />
          </div>
        )}
    </FeatureGate>
  );
}

function TakeWorn({ store }: { store: Store }) {
  const { t } = useTranslation();
  const toast = useToast();
  const items = useItems(false).data ?? [];
  const bins = (useBins(store).data ?? []).filter((bin) => bin.status === "active");
  const targets = useIssueTargets();
  const take = useTakeWorn(store);
  const [draft, setDraft] = useState<WornDraft>(emptyWorn);
  const change = (values: Partial<WornDraft>) => { setDraft((now) => ({ ...now, ...values })); };
  const send = () => {
    take.mutate(toWorn(draft, items), { onSuccess: () => { toast({ status: "ok", title: t("portal.worn.done") }); setDraft(emptyWorn()); } });
  };
  return (
    <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); send(); }}>
      <h2 className="text-lg font-semibold">{t("portal.worn.new")}</h2>
      <fieldset className="grid gap-4 md:grid-cols-3">
        <TargetFields label={t("portal.worn.from")} draft={draft} choices={targets} onChange={change} />
        <TextField label={t("portal.receive.note")} value={draft.note} onChange={(e) => { change({ note: e.target.value }); }} />
      </fieldset>
      <LineList lines={draft.lines} empty={emptyWornLine} onChange={(lines) => { change({ lines }); }}>
        {(line) => <WornLineFields {...line} items={items} bins={bins} />}
      </LineList>
      <div>
        <Button type="submit" disabled={take.isPending}>{t("portal.worn.submit")}</Button>
      </div>
    </form>
  );
}

/** The lot or the serial numbers of a part, in brackets. */
const batchText = ({ lot, serials = [] }: WornParts["lines"][number]) => {
  const batch = lot ?? serials.join(", ");
  return batch ? ` (${batch})` : "";
};

interface WornLineProps {
  index: number;
  row: WornRow;
  onChange: (values: Partial<WornRow>) => void;
  items: readonly Item[];
  bins: readonly Bin[];
}

function WornLineFields({ items, bins, ...line }: WornLineProps) {
  const { t } = useTranslation();
  const item = items.find((one) => one.id === line.row.itemId);
  return (
    <>
      <ItemField {...line} items={items} />
      <LotField {...line} item={item} />
      <CountField {...line} item={item} />
      <SelectField label={t("portal.worn.condition", { index: line.index })} value={line.row.condition} onValueChange={(condition) => { line.onChange({ condition }); }}
        options={wornConditions.map((value) => ({ value, label: t(`portal.worn.condition.${value}`) }))} />
      <BinField {...line} bins={bins} />
    </>
  );
}

function WornList({ store }: { store: Store }) {
  const { t } = useTranslation();
  const worn = useWornParts(store).data;
  const nameOf = useTargetName();
  if (!worn) {
    return <PageSkeleton />;
  }

  return worn.length === 0 ? <EmptyState title={t("portal.worn.none")} /> : (
    <ul className="flex flex-col gap-4">{worn.map((one) => <WornCard key={one.id} worn={one} target={nameOf(one)} />)}</ul>
  );
}

function WornCard({ worn, target }: { worn: WornParts; target: string }) {
  const { t, i18n } = useTranslation();
  const quantity = useQuantity();
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(worn.takenAt));
  return (
    <li className="flex flex-col gap-3 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5">
      <h2 className="font-semibold" translate="no">{t("portal.issues.heading", { target, date: day })}</h2>
      {worn.note && <p className="text-text-muted" translate="no">{worn.note}</p>}
      <ul className="flex flex-col gap-1">
        {worn.lines.map((line, index) => (
          <li key={index} translate="no">
            {line.itemCode}: {quantity(line.quantity)} {t(`portal.items.unit.${line.unit}`)}{batchText(line)} · {t(`portal.worn.condition.${line.condition}`)}
          </li>
        ))}
      </ul>
    </li>
  );
}
