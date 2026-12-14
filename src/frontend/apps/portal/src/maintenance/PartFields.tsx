import type { ChangeEvent } from "react";
import { useTranslation } from "@karry/i18n";
import { Checkbox, SelectField, TextField } from "@karry/ui";
import { useAssetTypes } from "../assets/api";
import { categories, criticalities, lifeUnits } from "./api";
import { unreadableDays, unreadableLife, type PartDraft } from "./partDraft";

export interface PartFieldsProps {
  draft: PartDraft;
  onChange: (change: Partial<PartDraft>) => void;
  /** The form was submitted once: unreadable numbers are now said. */
  checked: boolean;
}

/** What a part is and where it goes. */
export function IdentityFields({ draft, onChange }: PartFieldsProps) {
  const { t } = useTranslation();
  const types = useAssetTypes();
  const toggle = (code: string, on: boolean) => {
    onChange({ assetTypes: on ? [...draft.assetTypes, code] : draft.assetTypes.filter((type) => type !== code) });
  };

  return (
    <>
      <div className="grid gap-4 md:grid-cols-3">
        <TextField label={t("portal.maintenance.name")} required value={draft.name} onChange={(e) => { onChange({ name: e.target.value }); }} />
        <SelectField label={t("portal.maintenance.category")} value={draft.category} onValueChange={(category) => { onChange({ category }); }}
          options={categories.map((value) => ({ value, label: t(`portal.maintenance.category.${value}`) }))} />
        <SelectField label={t("portal.maintenance.criticality")} description={t("portal.maintenance.criticalityHint")} value={draft.criticality}
          onValueChange={(criticality) => { onChange({ criticality }); }} options={criticalities.map((value) => ({ value, label: value }))} />
      </div>
      <fieldset className="flex flex-col gap-2">
        <legend className="font-medium">{t("portal.maintenance.machines")}</legend>
        <div className="grid gap-x-4 sm:grid-cols-2 md:grid-cols-3">
          {(types.data ?? []).map((type) => (
            <Checkbox key={type.code} label={t(`portal.assets.type.${type.code}`, { defaultValue: type.code })}
              checked={draft.assetTypes.includes(type.code)} onChange={(e) => { toggle(type.code, e.target.checked); }} />
          ))}
        </div>
      </fieldset>
    </>
  );
}

/** How long it lasts, and how it is bought. */
export function SupplyFields({ draft, onChange, checked }: PartFieldsProps) {
  const { t } = useTranslation();
  const text = (key: "leadTimeDays" | "supplier" | "makerNumbers" | "otherNumbers" | (typeof lifeUnits)[number]) => ({
    value: draft[key],
    onChange: (e: ChangeEvent<HTMLInputElement>) => { onChange({ [key]: e.target.value }); },
  });
  const error = (wrong: boolean) => (checked && wrong ? t("portal.maintenance.numberInvalid") : undefined);

  return (
    <>
      <fieldset className="flex flex-col gap-2">
        <legend className="font-medium">{t("portal.maintenance.lives")}</legend>
        <p className="text-sm text-text-muted">{t("portal.maintenance.livesHint")}</p>
        <div className="grid gap-4 md:grid-cols-4">
          {lifeUnits.map((unit) => (
            <TextField key={unit} label={t(`portal.maintenance.lifeIn.${unit}`)} inputMode="decimal" error={error(unreadableLife(draft[unit]))} {...text(unit)} />
          ))}
        </div>
      </fieldset>
      <div className="grid gap-4 md:grid-cols-2">
        <TextField label={t("portal.maintenance.leadTime")} inputMode="numeric" error={error(unreadableDays(draft.leadTimeDays))} {...text("leadTimeDays")} />
        <TextField label={t("portal.maintenance.supplier")} {...text("supplier")} />
        <TextField label={t("portal.maintenance.makerNumbers")} description={t("portal.maintenance.numbersHint")} {...text("makerNumbers")} />
        <TextField label={t("portal.maintenance.otherNumbers")} {...text("otherNumbers")} />
      </div>
      <Checkbox label={t("portal.maintenance.abrasion")} checked={draft.abrasionSensitive} onChange={(e) => { onChange({ abrasionSensitive: e.target.checked }); }} />
    </>
  );
}
