import { useTranslation } from "@karry/i18n";
import { TextField } from "@karry/ui";

/** What the browser's colour picker can hold; anything else typed leaves the picker on the product's own colour. */
const pickable = /^#[0-9a-f]{6}$/i;

/** The company's brand colour, picked or typed as its code (W-12). The API still judges whether it is readable. */
export function ColourField({ value, onChange }: { value: string; onChange: (colour: string) => void }) {
  const { t } = useTranslation();
  return (
    <div className="flex items-end gap-2">
      <div className="flex-1">
        <TextField
          label={t("portal.company.colour")}
          description={t("portal.company.colourHint")}
          value={value}
          placeholder="#1F4E79"
          onChange={(e) => { onChange(e.target.value); }}
        />
      </div>
      <input
        type="color"
        aria-label={t("portal.company.colourPick")}
        value={pickable.test(value) ? value.toLowerCase() : "#1f4e79"}
        onChange={(e) => { onChange(e.target.value); }}
        className="size-[var(--karry-control-height)] shrink-0 cursor-pointer rounded-lg border-[length:var(--karry-border-width)] border-divider bg-surface p-1 disabled:cursor-not-allowed"
      />
    </div>
  );
}
