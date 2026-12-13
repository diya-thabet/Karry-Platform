import { intlLocale, useTranslation } from "@karry/i18n";
import { SelectField } from "@karry/ui";

const any = "any";

interface Props {
  label: string;
  anyLabel: string;
  codes: readonly string[];
  name: (code: string) => string;
  value: string;
  onChange: (code: string) => void;
}

/** A filter on codes the trail holds, picked by name, in the order of the reader's language. */
export function NamedFilterField({ label, anyLabel, codes, name, value, onChange }: Props) {
  const { i18n } = useTranslation();
  const named = codes.map((code) => ({ value: code, label: name(code) }));
  named.sort((a, b) => a.label.localeCompare(b.label, intlLocale(i18n.language)));

  return (
    <SelectField
      label={label}
      value={value || any}
      onValueChange={(picked) => { onChange(picked === any ? "" : picked); }}
      options={[{ value: any, label: anyLabel }, ...named]}
    />
  );
}
