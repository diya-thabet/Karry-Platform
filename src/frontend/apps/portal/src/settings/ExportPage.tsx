import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, PageHeader, StatusChip, useToast, type Status } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { saveFile } from "../imports/api";
import { Trail } from "../shell/Trail";

export const ExportRequestPermission = "tenancy.export.request";

const exportsKey = ["tenant-exports"];
const chips: Record<string, Status> = { preparing: "pending", ready: "ok", expired: "warning" };

/** While one is being prepared, the list is asked again this often. */
const PollMs = 5_000;

/**
 * The company takes its data out (US-P3-OPS-04): ask for a copy, wait for it, download it within seven days. Asking
 * needs the password again, as it is all of the company's data.
 */
export function ExportPage() {
  const { t } = useTranslation();
  const { loaded, can } = useAccess();

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }]} />}
        title={t("portal.dataExport.title")}
        description={t("portal.dataExport.description")}
      />
      {loaded && (can(ExportRequestPermission)
        ? <Exports />
        : <EmptyState title={t("portal.dataExport.noAccess")}>{t("portal.dataExport.noAccessHint")}</EmptyState>)}
    </div>
  );
}

function Exports() {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const list = useQuery({
    queryKey: exportsKey,
    queryFn: async () => (await api.GET("/api/v1/tenancy/exports")).data ?? [],
    refetchInterval: (query) => (query.state.data?.some((copy) => copy.status === "preparing") ? PollMs : false),
  });
  const request = useMutation({
    mutationFn: () => withStepUp(() => api.POST("/api/v1/tenancy/exports")),
    onSuccess: () => {
      toast({ title: t("portal.dataExport.requested"), status: "ok" });
      return queryClient.invalidateQueries({ queryKey: exportsKey });
    },
  });
  const download = useMutation({
    mutationFn: async (copy: { id: string; requestedAt: string }) => ({
      name: `karry-export-${copy.requestedAt.slice(0, 10)}.zip`,
      zip: (await api.GET("/api/v1/tenancy/exports/{exportId}/file", { params: { path: { exportId: copy.id } }, parseAs: "blob" })).data,
    }),
    onSuccess: ({ zip, name }) => {
      if (zip) {
        saveFile(zip, name);
      }
    },
  });
  const at = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" });
  const preparing = list.data?.some((copy) => copy.status === "preparing") ?? false;

  return (
    <div className="flex flex-col items-start gap-4">
      <Button loading={request.isPending} disabled={preparing} onClick={() => { request.mutate(); }}>
        {t("portal.dataExport.request")}
      </Button>
      <div className="w-full">
        <DataTable
          caption={t("portal.dataExport.title")}
          rows={list.data ?? []}
          rowKey={(copy) => copy.id}
          loading={list.isPending}
          empty={<EmptyState title={t("portal.dataExport.none")}>{t("portal.dataExport.noneHint")}</EmptyState>}
          columns={[
            { key: "asked", header: t("portal.dataExport.asked"), cell: (copy) => at.format(new Date(copy.requestedAt)) },
            {
              key: "status",
              header: t("portal.dataExport.status"),
              cell: (copy) => <StatusChip status={chips[copy.status] ?? "pending"}>{t(`portal.dataExport.status.${copy.status}`, { defaultValue: copy.status })}</StatusChip>,
            },
            { key: "until", header: t("portal.dataExport.until"), cell: (copy) => (copy.expiresAt ? at.format(new Date(copy.expiresAt)) : "") },
            {
              key: "file",
              header: t("portal.dataExport.file"),
              cell: (copy) => copy.status === "ready" && (
                <Button
                  variant="secondary"
                  aria-label={t("portal.dataExport.downloadOf", { date: at.format(new Date(copy.requestedAt)) })}
                  loading={download.isPending && download.variables.id === copy.id}
                  onClick={() => { download.mutate(copy); }}
                >
                  {t("portal.dataExport.download")}
                </Button>
              ),
            },
          ]}
        />
      </div>
    </div>
  );
}
