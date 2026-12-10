import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useTranslation } from "@karry/i18n";
import { Button, Card, ErrorState, PageHeader, PageSkeleton, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { Trail } from "../shell/Trail";
import { storagesKey, StoragesManagePermission, useStorage, type Storage } from "./api";
import { CalibrationCard } from "./CalibrationCard";
import { DeliveriesCard, DipsCard, DispensesCard } from "./MovementCards";
import { OpeningStockCard } from "./OpeningStockCard";
import { OtherUsesCard } from "./OtherUsesCard";
import { ReconciliationCard } from "./ReconciliationCard";
import { storageInput, useStorageDraft } from "./draft";
import { DetailFields } from "./StorageForm";

/** One tank or bowser: its details, its calibration tables, the stock it started from and what the tablets signed on it. */
export function StoragePage({ storageId }: { storageId: string }) {
  const { t } = useTranslation();
  const storage = useStorage(storageId);

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }, { to: "/settings/fuel-storages", label: t("portal.fuel.title") }]} />}
        title={storage.data ? `${storage.data.code} · ${storage.data.name}` : t("portal.fuel.title")}
      />
      {storage.isPending && <PageSkeleton />}
      {storage.isError && <ErrorState onRetry={() => void storage.refetch()} />}
      {storage.data && (
        <>
          <DetailsCard key={storage.data.version} held={storage.data} />
          <CalibrationCard storage={storage.data} />
          <OpeningStockCard storage={storage.data} />
          <ReconciliationCard storage={storage.data} />
          <DipsCard storage={storage.data} />
          <DeliveriesCard storage={storage.data} />
          <DispensesCard storage={storage.data} />
          <OtherUsesCard storage={storage.data} />
        </>
      )}
    </div>
  );
}

/** Name, capacity and meter, saved on the version read; archiving takes the storage out of use. */
function DetailsCard({ held }: { held: Storage }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [draft, setDraft] = useStorageDraft(held);
  const manages = can(StoragesManagePermission);
  const { save, move } = useStorageWrites(held);
  const named = (group: string, value: string) => t(`portal.fuel.${group}.${value}`, { defaultValue: value });

  return (
    <Card>
      <form className="flex flex-col gap-4" noValidate aria-label={t("portal.fuel.details")} onSubmit={(event) => { event.preventDefault(); save.mutate(storageInput(draft)); }}>
        <h2 className="text-lg font-semibold">{t("portal.fuel.details")}</h2>
        <p className="text-text-muted">{named("kind", held.kind)} · {named("product", held.product)} · {named("status", held.status)}</p>
        <fieldset className="flex flex-col gap-4" disabled={!manages}>
          <DetailFields draft={draft} onChange={(next) => { setDraft((current) => ({ ...current, ...next })); }} />
        </fieldset>
        {manages && (
          <div className="flex gap-3">
            <Button type="submit" loading={save.isPending}>{t("portal.fuel.save")}</Button>
            <Button variant="secondary" loading={move.isPending} onClick={() => { move.mutate(); }}>{t(held.status === "archived" ? "portal.fuel.restore" : "portal.fuel.archive")}</Button>
          </div>
        )}
      </form>
    </Card>
  );
}

/** Saving the details, and archiving or restoring. */
function useStorageWrites(held: Storage) {
  const { t } = useTranslation();
  const api = useApi();
  const queryClient = useQueryClient();
  const toast = useToast();
  const path = { storageId: held.id };
  const done = async () => {
    await queryClient.invalidateQueries({ queryKey: storagesKey });
    toast({ status: "ok", title: t("portal.fuel.saved") });
  };
  const save = useMutation({
    mutationFn: async (body: ReturnType<typeof storageInput>) =>
      (await api.PUT("/api/v1/fuel/storages/{storageId}", { params: { path, header: { "If-Match": held.version } }, body })).data,
    onSuccess: done,
  });
  const action = held.status === "archived" ? "/api/v1/fuel/storages/{storageId}/restore" : "/api/v1/fuel/storages/{storageId}/archive";
  const move = useMutation({ mutationFn: async () => (await api.POST(action, { params: { path } })).data, onSuccess: done });
  return { save, move };
}
