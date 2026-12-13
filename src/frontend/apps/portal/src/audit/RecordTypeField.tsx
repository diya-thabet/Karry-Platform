import { intlLocale, useTranslation } from "@karry/i18n";
import { SelectField } from "@karry/ui";
import { recordName, recordTypes } from "./records";

const any = "any";

/** The filter on the kind of record, picked by name, in the order of the reader's language. */
export function RecordTypeField({ value, onChange }: { value: string; onChange: (type: string) => void }) {
  const { t, i18n } = useTranslation();
  const named = recordTypes.map((type) => ({ value: type, label: recordName(t, type) }));
  named.sort((a, b) => a.label.localeCompare(b.label, intlLocale(i18n.language)));

  return (
    <SelectField
      label={t("portal.audit.entityType")}
      value={value || any}
      onValueChange={(picked) => { onChange(picked === any ? "" : picked); }}
      options={[{ value: any, label: t("portal.audit.anyRecord") }, ...named]}
    />
  );
}
