import { useMutation, useQuery } from "@tanstack/react-query";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, PageHeader } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { saveFile } from "../imports/api";

export const ReportsReadPermission = "documents.monthly-reports.read";

/** "2026-11-01" as the month it is, in the reader's language. */
function monthName(month: string, language: string): string {
  return new Intl.DateTimeFormat(intlLocale(language), { month: "long", year: "numeric", timeZone: "UTC" }).format(new Date(`${month}T00:00:00Z`));
}

/**
 * The monthly savings and integrity reports (US-P3-INT-02 AC3): one per month, newest first, each downloaded as the PDF
 * that was signed. Reports are made by the server on the 1st; the page only shows them.
 */
export function ReportsPage() {
  const { t } = useTranslation();
  const { loaded, can } = useAccess();
  if (loaded && !can(ReportsReadPermission)) {
    return (
      <div className="flex flex-col gap-4">
        <PageHeader title={t("portal.nav.reports")} />
        <EmptyState title={t("portal.reports.noAccess")}>{t("portal.reports.noAccessHint")}</EmptyState>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-6">
      <PageHeader title={t("portal.nav.reports")} description={t("portal.reports.description")} />
      {loaded && <Archive />}
    </div>
  );
}

function Archive() {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const reports = useQuery({ queryKey: ["monthly-reports"], queryFn: async () => (await api.GET("/api/v1/documents/monthly-reports")).data ?? [] });
  const download = useMutation({
    mutationFn: async (report: { id: string; month: string }) => ({
      name: `karry-report-${report.month.slice(0, 7)}.pdf`,
      pdf: (await api.GET("/api/v1/documents/monthly-reports/{reportId}", { params: { path: { reportId: report.id } }, parseAs: "blob" })).data,
    }),
    onSuccess: ({ pdf, name }) => {
      if (pdf) {
        saveFile(pdf, name);
      }
    },
  });

  return (
    <DataTable
      caption={t("portal.nav.reports")}
      rows={reports.data ?? []}
      rowKey={(report) => report.id}
      loading={reports.isPending}
      empty={<EmptyState title={t("portal.reports.none")}>{t("portal.reports.noneHint")}</EmptyState>}
      columns={[
        { key: "month", header: t("portal.reports.month"), cell: (report) => monthName(report.month, i18n.language) },
        { key: "made", header: t("portal.reports.made"), cell: (report) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(report.madeAt)) },
        {
          key: "pdf",
          header: t("portal.reports.file"),
          cell: (report) => (
            <Button
              variant="secondary"
              aria-label={t("portal.reports.downloadOf", { month: monthName(report.month, i18n.language) })}
              loading={download.isPending && download.variables.id === report.id}
              onClick={() => { download.mutate(report); }}
            >
              {t("portal.reports.download")}
            </Button>
          ),
        },
      ]}
    />
  );
}
