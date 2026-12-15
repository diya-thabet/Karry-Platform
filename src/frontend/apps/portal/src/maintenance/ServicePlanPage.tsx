import { useNavigate } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { EmptyState, PageHeader } from "@karry/ui";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MaintenanceFeature } from "./api";
import { PlanEditor } from "./PlanEditor";
import { usePlan } from "./plans";

const trail = (t: (key: string) => string) => <Trail steps={[{ to: "/maintenance/parts", label: t("portal.nav.maintenance") }, { to: "/maintenance/plans", label: t("portal.plans.title") }]} />;

/** Makes a plan (no id) or opens one. */
export function ServicePlanPage({ planId }: { planId: string | null }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const goBack = () => { void navigate({ to: "/maintenance/plans" }); };
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <div className="flex flex-col gap-4">
        <PageHeader breadcrumbs={trail(t)} title={planId ? t("portal.plans.edit") : t("portal.plans.new")} />
        {planId ? <Existing planId={planId} done={goBack} /> : <PlanEditor plan={null} done={goBack} />}
      </div>
    </FeatureGate>
  );
}

function Existing({ planId, done }: { planId: string; done: () => void }) {
  const { t } = useTranslation();
  const found = usePlan(planId);
  if (!found.data) {
    return found.isPending ? null : <EmptyState title={t("portal.plans.notFound")} />;
  }

  return <PlanEditor key={found.data.id} plan={found.data} done={done} />;
}
