import { useQuery } from "@tanstack/react-query";
import { Link, useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState, type ReactNode } from "react";
import { useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader, PageSkeleton, SelectField, TextField, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { useRecordDraft } from "../app/recordDraft";
import { useVersionedSave } from "../app/versionedSave";
import { Trail } from "../shell/Trail";
import { useSites } from "../sites/api";
import { InventoryFeature, kindsFor, StockReadPermission, storeKey, StoresManagePermission, useRefreshStore, type Store } from "./api";
import { ArchiveButton } from "./ArchiveButton";
import { BinsPanel } from "./BinsPanel";
import { KeepersPanel } from "./KeepersPanel";
import { SaveRow } from "./SaveRow";
import { StoreStatus } from "./StoreStatus";

/** One store with who keeps it, or a new store. */
export function StorePage({ storeId }: { storeId?: string }) {
  return (
    <FeatureGate feature={InventoryFeature}>
      {storeId === undefined ? <StoreForm store={null} /> : <ExistingStore storeId={storeId} />}
    </FeatureGate>
  );
}

function ExistingStore({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const store = useQuery({
    queryKey: storeKey(storeId),
    queryFn: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}", { params: { path: { warehouseId: storeId } } })).data ?? null,
  });
  if (store.isPending) {
    return <PageSkeleton />;
  }

  if (!store.data) {
    return <EmptyState icon={SearchX} title={t("portal.notFound")} />;
  }

  return (
    <div className="flex max-w-4xl flex-col gap-8">
      <StoreForm key={store.data.id} store={store.data} />
      <KeepersPanel store={store.data} />
      <BinsPanel store={store.data} />
    </div>
  );
}

interface StoreDraft {
  name: string;
  kind: string;
}

const toStoreDraft = (store: Store | null): StoreDraft => ({ name: store?.name ?? "", kind: store?.kind ?? "site" });

function useStoreSave(store: Store | null, body: StoreDraft & { siteId: string }, version: string | undefined, accept: (saved: Store) => void) {
  const { t } = useTranslation();
  const api = useApi();
  const navigate = useNavigate();
  const toast = useToast();
  const refresh = useRefreshStore();
  const path = { warehouseId: store?.id ?? "" };
  return useVersionedSave<Store>({
    send: async (expected) => {
      const { siteId, ...changes } = body;
      if (!store) {
        return (await api.POST("/api/v1/inventory/warehouses", { body: { siteId, ...changes } })).data;
      }

      const tag = expected ?? version;
      return (await api.PUT("/api/v1/inventory/warehouses/{warehouseId}", { params: { path, header: tag ? { "If-Match": tag } : {} }, body: changes })).data;
    },
    latest: async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}", { params: { path } })).data,
    accept,
    onReloaded: refresh,
    onSaved: async (saved) => {
      await refresh(saved);
      toast({ status: "ok", title: t("portal.stores.saved") });
      if (!store) {
        await navigate({ to: "/stock/stores/$storeId", params: { storeId: saved.id } });
      }
    },
  });
}

/** The name, kind and (for a new store) the site; a store never changes site. */
function StoreForm({ store }: { store: Store | null }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const editable = can(StoresManagePermission) && store?.status !== "archived";
  const { draft, setDraft, version, accept } = useRecordDraft(store, toStoreDraft);
  const [siteId, setSiteId] = useState(store?.siteId ?? "");
  const { save, conflict, keepMine, showTheirs } = useStoreSave(store, { ...draft, siteId }, version, accept);
  const change = (values: Partial<StoreDraft>) => { setDraft((current) => ({ ...current, ...values })); };

  return (
    <div className="flex max-w-4xl flex-col gap-6">
      <StoreHeader store={store} />

      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); save.mutate(undefined); }}>
        <StoreFields store={store} draft={draft} editable={editable} onChange={change}>
          {!store && <SiteField value={siteId} onChange={setSiteId} />}
        </StoreFields>

        <SaveRow
          editable={editable}
          conflict={conflict}
          busy={save.isPending}
          label={t(store ? "portal.stores.save" : "portal.stores.create")}
          onKeepMine={() => void keepMine()}
          onShowTheirs={() => void showTheirs()}
        />
      </form>

      {store && can(StoresManagePermission) && <ArchiveStore store={store} />}
    </div>
  );
}

function StoreFields({ store, draft, editable, onChange, children }: { store: Store | null; draft: StoreDraft; editable: boolean; onChange: (values: Partial<StoreDraft>) => void; children: ReactNode }) {
  const { t } = useTranslation();
  return (
    <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-3">
      <TextField label={t("portal.stores.name")} value={draft.name} required onChange={(e) => { onChange({ name: e.target.value }); }} />
      <SelectField
        label={t("portal.stores.kind")}
        value={draft.kind}
        onValueChange={(kind) => { onChange({ kind }); }}
        options={kindsFor(store).map((value) => ({ value, label: t(`portal.stores.kind.${value}`) }))}
        disabled={!editable}
      />
      {children}
    </fieldset>
  );
}

function StoreHeader({ store }: { store: Store | null }) {
  const { t } = useTranslation();
  return (
    <PageHeader
      breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />}
      title={store ? store.name : t("portal.stores.new")}
      titleTranslate={store ? "no" : undefined}
      status={store && <StoreStatus store={store} />}
    >
      {store?.status === "archived" && <p className="text-text-muted">{t("portal.stores.archivedHint")}</p>}
      {store && <StockLink storeId={store.id} />}
    </PageHeader>
  );
}

/** The way to what the store holds, for those who may read it. */
function StockLink({ storeId }: { storeId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  return can(StockReadPermission) ? (
    <Link to="/stock/stores/$storeId/stock" params={{ storeId }} className="font-semibold text-primary underline-offset-4 hover:underline">
      {t("portal.storeStock.open")}
    </Link>
  ) : null;
}

/** The site of a new store. */
function SiteField({ value, onChange }: { value: string; onChange: (siteId: string) => void }) {
  const { t } = useTranslation();
  const sites = useSites();
  return (
    <SelectField
      label={t("portal.stores.site")}
      value={value}
      onValueChange={onChange}
      options={(sites.data ?? []).map((site) => ({ value: site.id, label: site.name }))}
    />
  );
}

function ArchiveStore({ store }: { store: Store }) {
  const { t } = useTranslation();
  const api = useApi();
  const refresh = useRefreshStore();
  const active = store.status === "active";
  const params = { params: { path: { warehouseId: store.id } } };
  return (
    <ArchiveButton<Store>
      archived={!active}
      label={t(active ? "portal.stores.archive" : "portal.stores.restore")}
      done={t(active ? "portal.stores.archived" : "portal.stores.restored")}
      move={async () => active
        ? (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/archive", params)).data
        : (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/restore", params)).data}
      onMoved={refresh}
    />
  );
}
