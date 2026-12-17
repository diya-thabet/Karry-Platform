import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader, PageSkeleton, SelectField, TextField, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { useRecordDraft } from "../app/recordDraft";
import { useVersionedSave } from "../app/versionedSave";
import { Trail } from "../shell/Trail";
import { InventoryFeature, itemKey, ItemsManagePermission, useRefreshItem, type Item } from "./api";
import { ArchiveButton } from "./ArchiveButton";
import { itemCategories, itemCriticalities, itemTrackings, itemUnits, toDraft, toInput, type ItemDraft } from "./itemDraft";
import { Packs, PartNumbers } from "./ItemLists";
import { ItemStatus } from "./ItemStatus";
import { PrintLabelsButton } from "./PrintLabelsButton";
import { SaveRow } from "./SaveRow";

/** One item of the company's list, or a new one (US-P5-INV-02). */
export function ItemPage({ itemId }: { itemId?: string }) {
  return (
    <FeatureGate feature={InventoryFeature}>
      {itemId === undefined ? <ItemForm item={null} /> : <ExistingItem itemId={itemId} />}
    </FeatureGate>
  );
}

function ExistingItem({ itemId }: { itemId: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const item = useQuery({
    queryKey: itemKey(itemId),
    queryFn: async () => (await api.GET("/api/v1/inventory/items/{stockItemId}", { params: { path: { stockItemId: itemId } } })).data ?? null,
  });
  if (item.isPending) {
    return <PageSkeleton />;
  }

  return item.data ? <ItemForm key={item.data.id} item={item.data} /> : <EmptyState icon={SearchX} title={t("portal.notFound")} />;
}

function useItemSave(item: Item | null, draft: ItemDraft, version: string | undefined, accept: (saved: Item) => void) {
  const { t } = useTranslation();
  const api = useApi();
  const navigate = useNavigate();
  const toast = useToast();
  const refresh = useRefreshItem();
  const path = { stockItemId: item?.id ?? "" };
  return useVersionedSave<Item>({
    send: async (expected) => {
      if (!item) {
        return (await api.POST("/api/v1/inventory/items", { body: toInput(draft) })).data;
      }

      const tag = expected ?? version;
      return (await api.PUT("/api/v1/inventory/items/{stockItemId}", { params: { path, header: tag ? { "If-Match": tag } : {} }, body: toInput(draft) })).data;
    },
    latest: async () => (await api.GET("/api/v1/inventory/items/{stockItemId}", { params: { path } })).data,
    accept,
    onReloaded: refresh,
    onSaved: async (saved) => {
      await refresh(saved);
      toast({ status: "ok", title: t("portal.items.saved") });
      if (!item) {
        await navigate({ to: "/stock/items/$itemId", params: { itemId: saved.id } });
      }
    },
  });
}

function ItemForm({ item }: { item: Item | null }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const editable = can(ItemsManagePermission) && !item?.archived;
  const { draft, setDraft, version, accept } = useRecordDraft(item, toDraft);
  const { save, conflict, keepMine, showTheirs } = useItemSave(item, draft, version, accept);
  const change = (values: Partial<ItemDraft>) => { setDraft((current) => ({ ...current, ...values })); };

  return (
    <div className="flex max-w-4xl flex-col gap-6">
      <ItemHeader item={item} />

      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); save.mutate(undefined); }}>
        <Basics draft={draft} editable={editable} onChange={change} />
        <PartNumbers rows={draft.partNumbers} editable={editable} onChange={(partNumbers) => { change({ partNumbers }); }} />
        <Packs rows={draft.packs} editable={editable} unit={draft.unit} onChange={(packs) => { change({ packs }); }} />

        <SaveRow
          editable={editable}
          conflict={conflict}
          busy={save.isPending}
          label={t(item ? "portal.items.save" : "portal.items.create")}
          onKeepMine={() => void keepMine()}
          onShowTheirs={() => void showTheirs()}
        />
      </form>

      {item && can(ItemsManagePermission) && (
        <div className="flex flex-wrap gap-3">
          <PrintLabelsButton items={[item]} />
          <ArchiveItem item={item} />
        </div>
      )}
    </div>
  );
}

function ItemHeader({ item }: { item: Item | null }) {
  const { t } = useTranslation();
  return (
    <PageHeader
      breadcrumbs={<Trail steps={[{ to: "/stock/items", label: t("portal.items.title") }]} />}
      title={item ? item.sheet.name : t("portal.items.new")}
      titleTranslate={item ? "no" : undefined}
      status={item && <ItemStatus item={item} />}
    >
      {item?.archived && <p className="text-text-muted">{t("portal.items.archivedHint")}</p>}
    </PageHeader>
  );
}

/** Code, name and the choices every item has. */
function Basics({ draft, editable, onChange }: { draft: ItemDraft; editable: boolean; onChange: (values: Partial<ItemDraft>) => void }) {
  const { t } = useTranslation();
  const choice = (field: "category" | "unit" | "tracking" | "criticality", values: readonly string[]) => (
    <SelectField
      label={t(`portal.items.${field}`)}
      value={draft[field]}
      onValueChange={(value) => { onChange({ [field]: value }); }}
      options={values.map((value) => ({ value, label: t(`portal.items.${field}.${value}`) }))}
      disabled={!editable}
    />
  );
  return (
    <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-2">
      <TextField label={t("portal.items.code")} value={draft.code} required onChange={(e) => { onChange({ code: e.target.value }); }} />
      <TextField label={t("portal.items.name")} value={draft.name} required onChange={(e) => { onChange({ name: e.target.value }); }} />
      {choice("category", itemCategories)}
      {choice("unit", itemUnits)}
      {choice("tracking", itemTrackings)}
      {choice("criticality", itemCriticalities)}
    </fieldset>
  );
}

function ArchiveItem({ item }: { item: Item }) {
  const { t } = useTranslation();
  const api = useApi();
  const queryClient = useQueryClient();
  const refresh = useRefreshItem();
  const params = { params: { path: { stockItemId: item.id } } };
  return (
    <ArchiveButton<Item>
      archived={item.archived}
      label={t(item.archived ? "portal.items.restore" : "portal.items.archive")}
      done={t(item.archived ? "portal.items.restored" : "portal.items.archived")}
      move={async () => item.archived
        ? (await api.POST("/api/v1/inventory/items/{stockItemId}/restore", params)).data
        : (await api.POST("/api/v1/inventory/items/{stockItemId}/archive", params)).data}
      onMoved={async (saved) => {
        queryClient.setQueryData(itemKey(saved.id), saved);
        await refresh(saved);
      }}
    />
  );
}
