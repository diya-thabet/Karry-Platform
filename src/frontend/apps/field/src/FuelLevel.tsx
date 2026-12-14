import { Minus, Plus } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";

const step = 5;
const quarters = [0, 25, 50, 75, 100] as const;

const within = (percent: number) => Math.min(100, Math.max(0, percent));

/**
 * The fuel left in the tank at a shift's start or end, in whole percent. Large buttons for the levels a gauge is read
 * at, and minus and plus for between them: a thin slider could not be set with gloves or in the sun (UI review W-12).
 */
export function FuelLevel({ percent, onChange }: { percent: number; onChange: (percent: number) => void }) {
  const { t } = useTranslation();
  const label = t("field.start.fuel", { percent });
  const names = { 0: t("field.fuelLevel.empty"), 25: "¼", 50: "½", 75: "¾", 100: t("field.fuelLevel.full") };

  return (
    <div role="group" aria-label={label} className="flex flex-col gap-2">
      <p className="text-xl font-semibold" aria-live="polite">{label}</p>
      <div className="grid grid-cols-5 gap-2">
        {quarters.map((quarter) => (
          <Button key={quarter} variant={percent === quarter ? "primary" : "secondary"} aria-pressed={percent === quarter}
            onClick={() => { onChange(quarter); }} className="min-h-16 px-1 text-xl">{names[quarter]}</Button>
        ))}
      </div>
      <div className="grid grid-cols-2 gap-2">
        <Button variant="secondary" aria-label={t("field.fuelLevel.less")} disabled={percent === 0}
          onClick={() => { onChange(within(percent - step)); }} className="min-h-16"><Minus aria-hidden className="size-8" /></Button>
        <Button variant="secondary" aria-label={t("field.fuelLevel.more")} disabled={percent === 100}
          onClick={() => { onChange(within(percent + step)); }} className="min-h-16"><Plus aria-hidden className="size-8" /></Button>
      </div>
    </div>
  );
}
