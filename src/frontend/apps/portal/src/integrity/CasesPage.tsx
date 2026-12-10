import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { DataTable, EmptyState, ErrorState, PageHeader, SelectField, StatusChip } from "@karry/ui";
import { useSiteNames } from "../assets/api";
import { Trail } from "../shell/Trail";
import { caseStatuses, useCases, type CaseStatus, type IntegrityCase } from "./casesApi";

/** The cases of the caller's sites (US-P3-INT-01 AC3), the open ones first asked for. */
export function CasesPage() {
  const { t } = useTranslation();
  const { name } = useSiteNames();
  const [status, setStatus] = useState<CaseStatus>("open");
  const cases = useCases(status);

  return (
    <div className="flex flex-col gap-4">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/assets", label: t("portal.nav.assets") }, { to: "/assets/integrity", label: t("portal.integrity.flags.title") }]} />}
        title={t("portal.integrity.case.list")}
      />
      <SelectField label={t("portal.integrity.flags.status")} value={status} onValueChange={(value) => { setStatus(value as CaseStatus); }}
        options={caseStatuses.map((value) => ({ value, label: t(`portal.integrity.case.status.${value}`) }))} />
      {cases.isError ? (
        <ErrorState onRetry={() => void cases.refetch()} />
      ) : (
        <DataTable<IntegrityCase>
          caption={t("portal.integrity.case.list")}
          rows={cases.data ?? []}
          rowKey={(found) => found.id}
          loading={cases.isPending && cases.fetchStatus !== "idle"}
          empty={<EmptyState title={t("portal.integrity.case.none")} />}
          columns={[
            {
              key: "title",
              header: t("portal.integrity.case.title"),
              cell: (found) => (
                <Link to="/assets/integrity/cases/$caseId" params={{ caseId: found.id }} className="text-primary underline underline-offset-4" translate="no">{found.title}</Link>
              ),
            },
            { key: "site", header: t("portal.integrity.flags.site"), cell: (found) => (found.siteId ? name(found.siteId) : "—") },
            { key: "opened", header: t("portal.integrity.flags.opened"), cell: (found) => t("portal.integrity.case.date", { at: new Date(found.openedAt) }) },
            { key: "state", header: t("portal.integrity.flags.state"), cell: (found) => <CaseState found={found} /> },
          ]}
        />
      )}
    </div>
  );
}

export function CaseState({ found }: { found: IntegrityCase }) {
  const { t } = useTranslation();
  return found.resolution
    ? <StatusChip status="ok">{t("portal.integrity.flags.caseResolved", { resolution: found.resolution })}</StatusChip>
    : <StatusChip status="pending">{t(found.assignee ? "portal.integrity.case.assigned" : "portal.integrity.case.unassigned")}</StatusChip>;
}
