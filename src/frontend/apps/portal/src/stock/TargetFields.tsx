import { useTranslation } from "@karry/i18n";
import { SelectField, type SelectOption } from "@karry/ui";
import type { PartsTarget } from "./partsTarget";

interface TargetProps {
  label: string;
  draft: PartsTarget;
  choices: { orders: SelectOption[]; machines: SelectOption[] };
  onChange: (values: Partial<PartsTarget>) => void;
}

/** What parts go to, or come from. */
export function TargetFields({ label, draft, choices, onChange }: TargetProps) {
  const { t } = useTranslation();
  return (
    <>
      <SelectField label={label} value={draft.target} onValueChange={(target) => { onChange({ target: target === "machine" ? "machine" : "order" }); }}
        options={(["order", "machine"] as const).map((value) => ({ value, label: t(`portal.issues.for.${value}`) }))} />
      {draft.target === "order"
        ? <SelectField label={t("portal.issues.order")} value={draft.workOrderId} onValueChange={(workOrderId) => { onChange({ workOrderId }); }} options={choices.orders} />
        : <SelectField label={t("portal.issues.machine")} value={draft.assetId} onValueChange={(assetId) => { onChange({ assetId }); }} options={choices.machines} />}
    </>
  );
}
