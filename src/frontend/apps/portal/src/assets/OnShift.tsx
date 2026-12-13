import { useTranslation } from "@karry/i18n";
import { useFormat } from "./format";
import type { ShiftReading } from "./shiftReadings";

/** A shift's reading with its date, or a dash when no shift recorded one. */
export function OnShift({ reading, kind }: { reading: ShiftReading | undefined; kind: string }) {
  const { t } = useTranslation();
  const format = useFormat();
  return reading
    ? <span className="flex flex-col">{`${format.number(reading.value)} ${t(`portal.assets.unit.${kind}`)}`}<span className="text-sm text-text-muted">{format.dateTime(reading.at)}</span></span>
    : <span>—</span>;
}
