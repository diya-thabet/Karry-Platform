import { useMutation, useQuery } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { SearchX } from "lucide-react";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, SelectField, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { VersionConflict } from "../app/VersionConflict";
import { handlesVersionConflict, isVersionConflict } from "../app/conflicts";
import { useRecordDraft } from "../app/recordDraft";
import { Trail } from "../shell/Trail";
import { useSites } from "../sites/api";
import { InventoryFeature, storeKey, storeKinds, StoresManagePermission, useRefreshStore, type Store } from "./api";
import { KeepersPanel } from "./KeepersPanel";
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
    </div>
  );
}

/** The name, kind and (for a new store) the site; a store never changes site. */
function StoreForm({ store }: { store: Store | null }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const navigate = useNavigate();
  const refresh = useRefreshStore();
  const toast = useToast();
  const { can } = useAccess();
  const sites = useSites();
  const editable = can(StoresManagePermission) && store?.status !== "archived";
  const { draft, setDraft, version, accept } = useRecordDraft(store, (record) => ({ name: record?.name ?? "", kind: record?.kind ?? "site" }));
  const [siteId, setSiteId] = useState(store?.siteId ?? "");
  const [conflict, setConflict] = useState(false);
  const path = { warehouseId: store?.id ?? "" };

  const save = useMutation({
    meta: handlesVersionConflict,
    mutationFn: async (expected: string | undefined) => withStepUp(async () => {
      if (!store) {
        return (await api.POST("/api/v1/inventory/warehouses", { body: { siteId, ...draft } })).data;
      }

      const tag = expected ?? version;
      return (await api.PUT("/api/v1/inventory/warehouses/{warehouseId}", { params: { path, header: tag ? { "If-Match": tag } : {} }, body: draft })).data;
    }),
    onError: (error) => { setConflict(isVersionConflict(error)); },
    onSuccess: async (saved) => {
      if (!saved) {
        return;
      }

      accept(saved);
      setConflict(false);
      await refresh(saved);
      toast({ status: "ok", title: t("portal.stores.saved") });
      if (!store) {
        await navigate({ to: "/stock/stores/$storeId", params: { storeId: saved.id } });
      }
    },
  });

  const latest = async () => (await api.GET("/api/v1/inventory/warehouses/{warehouseId}", { params: { path } })).data;
  // The person chose to save their entries over the other change: from the current version, deliberately.
  const keepMine = async () => {
    const current = await latest();
    if (current) {
      save.mutate(current.version);
    }
  };
  // The person chose the other change: the form shows it and their entries are dropped.
  const showTheirs = async () => {
    const current = await latest();
    if (current) {
      accept(current);
      setConflict(false);
      await refresh(current);
    }
  };

  return (
    <div className="flex max-w-4xl flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/stock/stores", label: t("portal.stores.title") }]} />}
        title={store ? store.name : t("portal.stores.new")}
        titleTranslate={store ? "no" : undefined}
        status={store && <StoreStatus store={store} />}
      >
        {store?.status === "archived" && <p className="text-text-muted">{t("portal.stores.archivedHint")}</p>}
      </PageHeader>

      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); save.mutate(undefined); }}>
        <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-3">
          <TextField label={t("portal.stores.name")} value={draft.name} required onChange={(e) => { setDraft((current) => ({ ...current, name: e.target.value })); }} />
          <SelectField
            label={t("portal.stores.kind")}
            value={draft.kind}
            onValueChange={(kind) => { setDraft((current) => ({ ...current, kind })); }}
            options={storeKinds.map((value) => ({ value, label: t(`portal.stores.kind.${value}`) }))}
            disabled={!editable}
          />
          {!store && (
            <SelectField
              label={t("portal.stores.site")}
              value={siteId}
              onValueChange={setSiteId}
              options={(sites.data ?? []).map((site) => ({ value: site.id, label: site.name }))}
            />
          )}
        </fieldset>

        {conflict && <VersionConflict busy={save.isPending} onKeepMine={() => void keepMine()} onShowTheirs={() => void showTheirs()} />}

        {editable && (
          <div>
            <Button type="submit" loading={save.isPending}>{store ? t("portal.stores.save") : t("portal.stores.create")}</Button>
          </div>
        )}
      </form>

      {store && can(StoresManagePermission) && <ArchiveStore store={store} />}
    </div>
  );
}

function ArchiveStore({ store }: { store: Store }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const refresh = useRefreshStore();
  const toast = useToast();
  const active = store.status === "active";
  const move = useMutation({
    mutationFn: async () => withStepUp(async () => {
      const params = { params: { path: { warehouseId: store.id } } };
      return active
        ? (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/archive", params)).data
        : (await api.POST("/api/v1/inventory/warehouses/{warehouseId}/restore", params)).data;
    }),
    onSuccess: async (saved) => {
      if (saved) {
        await refresh(saved);
        toast({ status: "ok", title: t(active ? "portal.stores.archived" : "portal.stores.restored") });
      }
    },
  });

  return (
    <div>
      <Button variant={active ? "secondary" : undefined} loading={move.isPending} onClick={() => { move.mutate(); }}>
        {t(active ? "portal.stores.archive" : "portal.stores.restore")}
      </Button>
    </div>
  );
}
