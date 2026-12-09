import { useTranslation } from "@karry/i18n";
import { SelectField, TextField } from "@karry/ui";
import { useSites } from "../sites/api";
import { fuelProducts, storageKinds } from "./api";
import type { StorageDraft } from "./draft";

interface FieldsProps {
  draft: StorageDraft;
  onChange: (change: Partial<StorageDraft>) => void;
}

/** What a storage is for good (asked when it is registered only). */
export function IdentityFields({ draft, onChange }: FieldsProps) {
  const { t } = useTranslation();
  const sites = useSites();
  return (
    <>
      <SelectField label={t("portal.fuel.site")} value={draft.siteId || undefined} options={(sites.data ?? []).map((s) => ({ value: s.id, label: `${s.code} · ${s.name}` }))}
        onValueChange={(siteId) => { onChange({ siteId }); }} />
      <TextField label={t("portal.fuel.code")} value={draft.code} maxLength={20} onChange={(event) => { onChange({ code: event.currentTarget.value }); }} />
      <SelectField label={t("portal.fuel.kind")} value={draft.kind} options={storageKinds.map((kind) => ({ value: kind, label: t(`portal.fuel.kind.${kind}`) }))}
        onValueChange={(kind) => { onChange({ kind }); }} />
      <SelectField label={t("portal.fuel.product")} value={draft.product} options={fuelProducts.map((product) => ({ value: product, label: t(`portal.fuel.product.${product}`) }))}
        onValueChange={(product) => { onChange({ product }); }} />
    </>
  );
}

/** What may change later: name, capacity and the dispenser's meter. */
export function DetailFields({ draft, onChange }: FieldsProps) {
  const { t } = useTranslation();
  return (
    <>
      <TextField label={t("portal.fuel.name")} value={draft.name} maxLength={100} onChange={(event) => { onChange({ name: event.currentTarget.value }); }} />
      <TextField label={t("portal.fuel.capacity")} inputMode="decimal" value={draft.capacity} onChange={(event) => { onChange({ capacity: event.currentTarget.value }); }} />
      <TextField label={t("portal.fuel.meterSerial")} value={draft.meterSerial} maxLength={50} onChange={(event) => { onChange({ meterSerial: event.currentTarget.value }); }} />
    </>
  );
}
