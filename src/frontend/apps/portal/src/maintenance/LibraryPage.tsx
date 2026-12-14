import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, PageHeader } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MaintenanceFeature, MaintenanceManagePermission, partKey, partsKey, useParts, usePartText, type LibraryPart } from "./api";

/** The parts Karry proposes; taking one copies it into the company's catalogue as a draft (US-P4-MNT-01 AC2). */
export function LibraryPage() {
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <Library />
    </FeatureGate>
  );
}

function Library() {
  const { t } = useTranslation();
  const api = useApi();
  const text = usePartText();
  const library = useQuery({
    queryKey: ["maintenance", "library"],
    queryFn: async () => (await api.GET("/api/v1/maintenance/component-library")).data?.items ?? [],
    staleTime: Infinity,
  });
  const name = (part: LibraryPart) => t(`portal.maintenance.libraryPart.${part.key}`, { defaultValue: part.key });

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/maintenance/parts", label: t("portal.maintenance.title") }]} />}
        title={t("portal.maintenance.fromLibrary")}
      >
        <p className="text-text-muted">{t("portal.maintenance.libraryHint")}</p>
      </PageHeader>
      <DataTable<LibraryPart>
        caption={t("portal.maintenance.fromLibrary")}
        rows={library.data ?? []}
        rowKey={(part) => part.key}
        loading={library.isPending}
        empty={<EmptyState title={t("portal.maintenance.libraryEmpty")} />}
        columns={[
          { key: "name", header: t("portal.maintenance.name"), cell: name },
          { key: "machines", header: t("portal.maintenance.machines"), cell: (part) => text.machines(part.assetTypes) },
          { key: "lives", header: t("portal.maintenance.lives"), cell: (part) => text.lives(part.lives) },
          { key: "add", header: t("portal.maintenance.status"), cell: (part) => <Take part={part} name={name(part)} /> },
        ]}
      />
    </div>
  );
}

/** "Add" for a part not yet in the catalogue, under whatever name (archived ones count: they are restored instead). */
function Take({ part, name }: { part: LibraryPart; name: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const parts = useParts(true);
  const add = useMutation({
    mutationFn: async () => (await api.POST("/api/v1/maintenance/component-library/{libraryKey}", { params: { path: { libraryKey: part.key } }, body: { name } })).data,
    onSuccess: async (saved) => {
      if (saved) {
        await queryClient.invalidateQueries({ queryKey: partsKey });
        queryClient.setQueryData(partKey(saved.id), saved);
        await navigate({ to: "/maintenance/parts/$partId", params: { partId: saved.id } });
      }
    },
  });

  if (parts.data?.some((known) => known.libraryKey === part.key)) {
    return <span className="text-text-muted">{t("portal.maintenance.inCatalogue")}</span>;
  }

  return can(MaintenanceManagePermission) && parts.data ? (
    <Button type="button" variant="secondary" loading={add.isPending} aria-label={t("portal.maintenance.addNamed", { name })} onClick={() => { add.mutate(); }}>
      {t("portal.maintenance.take")}
    </Button>
  ) : null;
}
