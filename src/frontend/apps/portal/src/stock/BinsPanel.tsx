import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, TextField, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { StoresManagePermission, StoresReadPermission, type Bin, type Store } from "./api";
import { binsKey, useBins } from "./stockApi";

/** The bins of a store (US-P5-INV-01 AC3): a store that has bins puts every line in one; an emptied bin is archived, never removed. */
export function BinsPanel({ store }: { store: Store }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const bins = useBins(store);
  const manages = can(StoresManagePermission) && store.status === "active";
  if (!can(StoresReadPermission)) {
    return null;
  }

  return (
    <section className="flex flex-col gap-4">
      <h2 className="text-lg font-semibold">{t("portal.bins.title")}</h2>
      <DataTable<Bin>
        caption={t("portal.bins.title")}
        rows={bins.data ?? []}
        rowKey={(bin) => bin.id}
        loading={bins.isPending && bins.fetchStatus !== "idle"}
        empty={<EmptyState title={t("portal.bins.none")} />}
        columns={[
          { key: "code", header: t("portal.bins.code"), cell: (bin) => <span translate="no">{bin.code}</span> },
          { key: "status", header: t("portal.stores.status"), cell: (bin) => t(`portal.stores.status.${bin.status}`) },
          { key: "archive", header: "", cell: (bin) => manages && bin.status === "active" && <ArchiveBin store={store} bin={bin} /> },
        ]}
      />
      {manages && <AddBin store={store} />}
    </section>
  );
}

function useBinMove<T>(store: Store, send: (input: T) => Promise<unknown>) {
  const queryClient = useQueryClient();
  return useMutation({ mutationFn: send, onSuccess: async () => { await queryClient.invalidateQueries({ queryKey: binsKey(store) }); } });
}

function ArchiveBin({ store, bin }: { store: Store; bin: Bin }) {
  const { t } = useTranslation();
  const api = useApi();
  const archive = useBinMove(store, async () => api.POST("/api/v1/inventory/warehouses/{warehouseId}/bins/{binId}/archive", { params: { path: { warehouseId: store.id, binId: bin.id } } }));
  return <Button type="button" variant="secondary" disabled={archive.isPending} onClick={() => { archive.mutate(undefined); }}>{t("portal.bins.archive", { code: bin.code })}</Button>;
}

function AddBin({ store }: { store: Store }) {
  const { t } = useTranslation();
  const api = useApi();
  const toast = useToast();
  const [code, setCode] = useState("");
  const add = useBinMove(store, async (bin: { code: string }) => api.POST("/api/v1/inventory/warehouses/{warehouseId}/bins", { params: { path: { warehouseId: store.id } }, body: { code: bin.code, name: null } }));
  return (
    <form
      aria-label={t("portal.bins.add")}
      className="flex flex-wrap items-end gap-3"
      noValidate
      onSubmit={(event) => { event.preventDefault(); add.mutate({ code }, { onSuccess: () => { setCode(""); toast({ status: "ok", title: t("portal.bins.added") }); } }); }}
    >
      <TextField label={t("portal.bins.code")} value={code} required onChange={(e) => { setCode(e.target.value); }} />
      <Button type="submit" disabled={add.isPending}>{t("portal.bins.add")}</Button>
    </form>
  );
}
