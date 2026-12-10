import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import type { HeatCell } from "./dashboardApi";
import { useFuelFormat } from "./format";

const cell = 8;

interface MachineDays {
  assetId: string;
  assetCode: string;
  days: Map<string, HeatCell>;
}

function byMachine(cells: HeatCell[]): MachineDays[] {
  const machines = new Map<string, MachineDays>();
  for (const found of cells) {
    const machine = machines.get(found.assetId) ?? { assetId: found.assetId, assetCode: found.assetCode, days: new Map<string, HeatCell>() };
    machine.days.set(found.day, found);
    machines.set(found.assetId, machine);
  }

  return [...machines.values()].sort((a, b) => a.assetCode.localeCompare(b.assetCode));
}

/**
 * The litres each machine took each day, darker for more; a day with an anomaly is outlined. Each machine's code opens its
 * intervals below.
 */
export function Heatmap({ cells, days, onSelect }: { cells: HeatCell[]; days: string[]; onSelect: (assetId: string) => void }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  const shown = new Set(days);
  const most = Math.max(1, ...cells.filter((c) => shown.has(c.day)).map((c) => Number(c.litres)));

  return (
    <ul className="flex flex-col gap-1">
      {byMachine(cells.filter((c) => shown.has(c.day))).map((machine) => (
        <li key={machine.assetId} className="flex flex-wrap items-center gap-2">
          <Button variant="ghost" className="w-28 justify-start" onClick={() => { onSelect(machine.assetId); }}>
            <span translate="no">{machine.assetCode}</span>
          </Button>
          <div dir="ltr" className="overflow-x-auto">
            <svg role="img" aria-label={t("portal.fuel.dashboard.heat.label", { asset: machine.assetCode, days: machine.days.size })}
              width={days.length * cell} height={cell * 2}>
              {days.map((day, i) => {
                const found = machine.days.get(day);
                return (
                  <rect key={day} x={i * cell} y={0} width={cell - 1} height={cell * 2 - 1}
                    className={found?.anomaly ? "text-primary stroke-danger" : "text-primary"} strokeWidth={found?.anomaly ? 2 : 0}
                    fill="currentColor" opacity={found ? 0.25 + 0.75 * (Number(found.litres) / most) : 0.07}>
                    {found && <title>{t(found.anomaly ? "portal.fuel.dashboard.heat.cellAbove" : "portal.fuel.dashboard.heat.cell", { day: format.day(day), litres: format.number(found.litres) })}</title>}
                  </rect>
                );
              })}
            </svg>
          </div>
        </li>
      ))}
    </ul>
  );
}
