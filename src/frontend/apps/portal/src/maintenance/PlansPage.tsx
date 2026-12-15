import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { Button, DataTable, EmptyState, PageHeader } from "@karry/ui";
import { useAccess } from "../app/api";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MaintenanceFeature } from "./api";
import { DueTable } from "./DueTable";
import { PlansManagePermission, useDue, usePlans, type Plan } from "./plans";
import { WindowForm } from "./WindowForm";

/** US-P4-MNT-07: what is due on the machines, and the plans it comes from. */
export function PlansPage() {
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <Plans />
    </FeatureGate>
  );
}

function Plans() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const due = useDue();
  const plans = usePlans();

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/maintenance/parts", label: t("portal.nav.maintenance") }]} />}
        title={t("portal.plans.title")}
        description={t("portal.plans.description")}
        actions={can(PlansManagePermission) && <Button asChild><Link to="/maintenance/plans/new">{t("portal.plans.new")}</Link></Button>}
      />
      <WindowForm />
      <section aria-label={t("portal.plans.dueTitle")} className="flex flex-col gap-2">
        <h2 className="text-lg font-semibold">{t("portal.plans.dueTitle")}</h2>
        <DueTable items={due.data ?? []} loading={due.isPending && due.fetchStatus !== "idle"} />
      </section>
      <section aria-label={t("portal.plans.listTitle")} className="flex flex-col gap-2">
        <h2 className="text-lg font-semibold">{t("portal.plans.listTitle")}</h2>
        <DataTable<Plan>
          caption={t("portal.plans.listTitle")}
          rows={plans.data ?? []}
          rowKey={(plan) => plan.id}
          loading={plans.isPending && plans.fetchStatus !== "idle"}
          empty={<EmptyState title={t("portal.plans.none")} />}
          columns={[
            { key: "name", header: t("portal.plans.name"), cell: (plan) => <Link to="/maintenance/plans/$planId" params={{ planId: plan.id }} className="font-semibold text-primary underline-offset-4 hover:underline">{plan.name}</Link> },
            { key: "for", header: t("portal.plans.for"), cell: (plan) => (plan.assetType ? <span translate="no">{plan.assetType}</span> : t("portal.plans.oneMachine")) },
            { key: "tasks", header: t("portal.plans.tasks"), cell: (plan) => plan.tasks.length },
          ]}
        />
      </section>
    </div>
  );
}
