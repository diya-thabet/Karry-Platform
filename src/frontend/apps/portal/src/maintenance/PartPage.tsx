import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { SearchX } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, EmptyState, PageHeader, PageSkeleton, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MaintenanceFeature, MaintenanceManagePermission, partKey, partsKey, type Part } from "./api";
import { PartForm } from "./PartForm";
import { PartStatus } from "./PartStatus";
import { PartSummary } from "./PartSummary";

/** One part of the catalogue, or a new one (US-P4-MNT-01). */
export function PartPage({ partId }: { partId?: string }) {
  return (
    <FeatureGate feature={MaintenanceFeature}>
      {partId === undefined ? <Sheet part={null} /> : <KnownPart partId={partId} />}
    </FeatureGate>
  );
}

function KnownPart({ partId }: { partId: string }) {
  const { t } = useTranslation();
  const api = useApi();
  const part = useQuery({
    queryKey: partKey(partId),
    queryFn: async () => (await api.GET("/api/v1/maintenance/component-types/{componentTypeId}", { params: { path: { componentTypeId: partId } } })).data ?? null,
  });
  if (part.isPending) {
    return <PageSkeleton />;
  }

  return part.data ? <Sheet key={part.data.id} part={part.data} /> : <EmptyState icon={SearchX} title={t("portal.notFound")} />;
}

/** The head of the page, then the form for those who may change the part, else its summary. */
function Sheet({ part }: { part: Part | null }) {
  const { can } = useAccess();
  const manages = can(MaintenanceManagePermission);
  const readOnly = part !== null && (!manages || part.status === "archived");

  return (
    <div className="flex max-w-4xl flex-col gap-6">
      {part ? <KnownHeader part={part} manages={manages} /> : <Header />}
      {readOnly ? <PartSummary part={part} /> : <PartForm part={part} />}
    </div>
  );
}

function Header({ title, ...rest }: Partial<Parameters<typeof PageHeader>[0]>) {
  const { t } = useTranslation();
  return (
    <PageHeader breadcrumbs={<Trail steps={[{ to: "/maintenance/parts", label: t("portal.maintenance.title") }]} />}
      title={title ?? t("portal.maintenance.new")} {...rest} />
  );
}

/** A known part's name, state and notes, with archive or restore for those who may. */
function KnownHeader({ part, manages }: { part: Part; manages: boolean }) {
  const { t } = useTranslation();
  return (
    <Header title={part.sheet.name} titleTranslate="no" status={<PartStatus part={part} />} actions={manages && <ArchiveButton part={part} />}>
      {part.status === "archived" && <p className="text-text-muted">{t("portal.maintenance.archivedHint")}</p>}
      {part.sheet.unconfirmed && <p className="font-medium">{t("portal.maintenance.draftHint")}</p>}
    </Header>
  );
}

function ArchiveButton({ part }: { part: Part }) {
  const { t } = useTranslation();
  const api = useApi();
  const queryClient = useQueryClient();
  const toast = useToast();
  const archived = part.status === "archived";
  const move = useMutation({
    mutationFn: async () => {
      const params = { path: { componentTypeId: part.id } };
      return archived
        ? (await api.POST("/api/v1/maintenance/component-types/{componentTypeId}/restore", { params })).data
        : (await api.POST("/api/v1/maintenance/component-types/{componentTypeId}/archive", { params })).data;
    },
    onSuccess: async (saved) => {
      if (saved) {
        await queryClient.invalidateQueries({ queryKey: partsKey });
        queryClient.setQueryData(partKey(saved.id), saved);
        toast({ status: "ok", title: t(archived ? "portal.maintenance.restored" : "portal.maintenance.archived") });
      }
    },
  });

  return (
    <Button type="button" variant="secondary" loading={move.isPending} onClick={() => { move.mutate(); }}>
      {t(archived ? "portal.maintenance.restore" : "portal.maintenance.archive")}
    </Button>
  );
}
