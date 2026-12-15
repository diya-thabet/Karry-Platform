import { useTranslation } from "@karry/i18n";
import { SelectField } from "@karry/ui";
import { useAssetTypes } from "../assets/api";
import { useMachines } from "./machines";
import type { Scope } from "./planDrafts";

/** What a plan is for (set once): a machine type, or one machine. */
export function PlanScopeFields({ scope, change }: { scope: Scope; change: (scope: Scope) => void }) {
  const { t } = useTranslation();
  const types = useAssetTypes();
  const machines = useMachines();
  return (
    <div className="grid gap-4 md:grid-cols-2">
      <SelectField label={t("portal.plans.for")} value={scope.kind} onValueChange={(value) => { change({ ...scope, kind: value === "machine" ? "machine" : "type" }); }}
        options={[{ value: "type", label: t("portal.plans.forType") }, { value: "machine", label: t("portal.plans.forMachine") }]} />
      {scope.kind === "type"
        ? <SelectField label={t("portal.plans.machineType")} value={scope.type} onValueChange={(value) => { change({ ...scope, type: value }); }} options={(types.data ?? []).map((type) => ({ value: type.code, label: type.code }))} />
        : <SelectField label={t("portal.workOrders.machine")} value={scope.machine} onValueChange={(value) => { change({ ...scope, machine: value }); }} options={(machines.data ?? []).map((asset) => ({ value: asset.id, label: `${asset.code} ${asset.name}`.trim() }))} />}
    </div>
  );
}
