import { useMutation, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Card, Checkbox, DataTable, Dialog, EmptyState, ErrorState, PageHeader, StatusChip, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { Trail } from "../shell/Trail";
import { useSites } from "../sites/api";
import { storagesKey, StoragesManagePermission, StoragesReadPermission, useStorages, type Storage } from "./api";
import { useFuelFormat } from "./format";
import { storageInput, useStorageDraft } from "./draft";
import { FuelPriceCard } from "./FuelPriceCard";
import { PricesManagePermission } from "./prices";
import { DetailFields, IdentityFields } from "./StorageForm";

/** The company's tanks and bowsers (US-P3-FUEL-01, ADR-0046). */
export function StoragesPage() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const [registering, setRegistering] = useState(false);

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }]} />}
        title={t("portal.fuel.title")}
        description={t("portal.fuel.description")}
      />
      <div className="flex flex-wrap gap-2">
        {can(StoragesManagePermission) && <Button onClick={() => { setRegistering(true); }}>{t("portal.fuel.register")}</Button>}
        {can(StoragesReadPermission) && (
          <Button variant="secondary" asChild>
            <Link to="/assets/fuel">{t("portal.fuel.dashboard.title")}</Link>
          </Button>
        )}
      </div>
      <StorageList />
      {can(PricesManagePermission) && <FuelPriceCard />}
      {registering && <RegisterDialog onClose={() => { setRegistering(false); }} />}
    </div>
  );
}

function StorageList() {
  const { t } = useTranslation();
  const [includeArchived, setIncludeArchived] = useState(false);
  const storages = useStorages(includeArchived);
  const sites = useSites(true);
  const format = useFuelFormat();
  const siteCode = (id: string) => sites.data?.find((s) => s.id === id)?.code ?? "—";

  if (storages.isError) {
    return <ErrorState onRetry={() => void storages.refetch()} />;
  }

  return (
    <Card>
      <div className="flex flex-col gap-4">
        <Checkbox label={t("portal.fuel.showArchived")} checked={includeArchived} onChange={(event) => { setIncludeArchived(event.currentTarget.checked); }} />
        <DataTable<Storage>
          caption={t("portal.fuel.title")}
          rows={storages.data ?? []}
          rowKey={(s) => s.id}
          loading={storages.isPending}
          empty={<EmptyState title={t("portal.fuel.none")} />}
          columns={[
            { key: "code", header: t("portal.fuel.code"), cell: (s) => <Link to="/settings/fuel-storages/$storageId" params={{ storageId: s.id }}>{s.code}</Link> },
            { key: "name", header: t("portal.fuel.name"), cell: (s) => s.name },
            { key: "site", header: t("portal.fuel.site"), cell: (s) => siteCode(s.siteId) },
            { key: "kind", header: t("portal.fuel.kind"), cell: (s) => t(`portal.fuel.kind.${s.kind}`, { defaultValue: s.kind }) },
            { key: "product", header: t("portal.fuel.product"), cell: (s) => t(`portal.fuel.product.${s.product}`, { defaultValue: s.product }) },
            { key: "capacity", header: t("portal.fuel.capacity"), cell: (s) => format.number(s.capacityLitres) },
            { key: "status", header: t("portal.fuel.status"), cell: (s) => <StatusChip status={s.status === "active" ? "ok" : "pending"}>{t(`portal.fuel.status.${s.status}`, { defaultValue: s.status })}</StatusChip> },
          ]}
        />
      </div>
    </Card>
  );
}

function RegisterDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const api = useApi();
  const queryClient = useQueryClient();
  const toast = useToast();
  const [draft, setDraft] = useStorageDraft();
  const change = (next: Partial<typeof draft>) => { setDraft((current) => ({ ...current, ...next })); };
  const register = useMutation({
    mutationFn: async () => (await api.POST("/api/v1/fuel/storages", { body: storageInput(draft) })).data,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: storagesKey });
      toast({ status: "ok", title: t("portal.fuel.registered") });
      onClose();
    },
  });

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { onClose(); } }}
      title={t("portal.fuel.register")}
      description={t("portal.fuel.description")}
      closeLabel={t("common.close")}
      footer={(
        <>
          <Button variant="secondary" onClick={onClose}>{t("portal.fuel.cancel")}</Button>
          <Button loading={register.isPending} onClick={() => { register.mutate(); }}>{t("portal.fuel.save")}</Button>
        </>
      )}
    >
      <div className="flex flex-col gap-4">
        <IdentityFields draft={draft} onChange={change} />
        <DetailFields draft={draft} onChange={change} />
      </div>
    </Dialog>
  );
}
