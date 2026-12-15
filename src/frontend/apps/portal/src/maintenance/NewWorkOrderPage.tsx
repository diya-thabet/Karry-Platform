import { useNavigate } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import { PageHeader } from "@karry/ui";
import { FeatureGate } from "../app/FeatureGate";
import { Trail } from "../shell/Trail";
import { MaintenanceFeature } from "./api";
import { NewWorkOrderForm } from "./NewWorkOrderForm";

/** Asks for work on a machine; the new work order opens when it is made. */
export function NewWorkOrderPage() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  return (
    <FeatureGate feature={MaintenanceFeature}>
      <div className="flex flex-col gap-4">
        <PageHeader
          breadcrumbs={<Trail steps={[{ to: "/maintenance/parts", label: t("portal.nav.maintenance") }, { to: "/maintenance/work-orders", label: t("portal.workOrders.title") }]} />}
          title={t("portal.workOrders.new")}
        />
        <NewWorkOrderForm done={(order) => { void navigate({ to: "/maintenance/work-orders/$workOrderId", params: { workOrderId: order.id } }); }} />
      </div>
    </FeatureGate>
  );
}
