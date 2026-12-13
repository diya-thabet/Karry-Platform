import type { MeterRow, MeterStateRow } from "@karry/offline";
import { useTranslation } from "@karry/i18n";

/**
 * Where the meter stood: the end of its last shift, which the start is checked against. A meter no shift has read yet
 * shows the office's reading instead (W-8), for the operator's eye only.
 */
export function PreviousValue({ lastEnd, office, unit }: { lastEnd: MeterStateRow["lastEnd"]; office: MeterRow["office"]; unit: string }) {
  const { t } = useTranslation();
  if (lastEnd) {
    return <p>{t("field.start.previous", { value: lastEnd.value, unit, at: new Date(lastEnd.at) })}</p>;
  }

  return <p>{office
    ? t("field.start.officeReading", { value: office.value, unit, at: new Date(office.at) })
    : t("field.start.noPrevious")}</p>;
}
