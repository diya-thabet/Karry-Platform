import { useTranslation } from "@karry/i18n";
import { TextField } from "@karry/ui";
import type { useReadings } from "./installed";

export function ReadingFields({ readings }: { readings: ReturnType<typeof useReadings> }) {
  const { t } = useTranslation();
  return (
    <>
      {readings.values.map(({ meter, text, value }) => (
        <TextField
          key={meter.id}
          label={t("portal.installed.reading", { unit: t(`portal.assets.unit.${meter.kind}`) })}
          inputMode="decimal"
          value={text}
          error={text.trim() !== "" && value === null ? t("portal.assets.readingInvalid") : undefined}
          onChange={(event) => { readings.set(meter.id, event.currentTarget.value); }}
        />
      ))}
    </>
  );
}
