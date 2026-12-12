import { useEffect, useState } from "react";
import { useTranslation } from "@karry/i18n";
import type { KarryOfflineDb, MeterRow, StoredAsset } from "@karry/offline";
import { readMeterState } from "./meterState";
import { lastReading, readRefuels, type KnownRefuel, type MeterSeen } from "./refuelHistory";
import { entryMeter } from "./startRules";

interface History { refuel: KnownRefuel | null; meter: MeterRow | null; reading: MeterSeen | null }

async function historyOf(db: KarryOfflineDb, assetId: string): Promise<History> {
  const refuels = await readRefuels(db, assetId);
  const meter = entryMeter(await db.meters.where("assetId").equals(assetId).toArray());
  const reading = meter ? lastReading(meter.id, await readMeterState(db, meter.id), refuels) : null;
  return { refuel: refuels[0] ?? null, meter, reading };
}

/** What to compare with before refuelling (US-P3-FUEL-03 AC1): the machine's last refuel, its last meter value, its tank. */
export function MachineHistory({ db, machine }: { db: KarryOfflineDb; machine: StoredAsset }) {
  const { t } = useTranslation();
  const [history, setHistory] = useState<History | null>(null);
  useEffect(() => {
    let active = true;
    void historyOf(db, machine.id).then((found) => {
      if (active) {
        setHistory(found);
      }
    });
    return () => { active = false; };
  }, [db, machine.id]);
  if (history === null) {
    return null;
  }

  const { refuel, meter, reading } = history;
  const tank = machine.fuelTankLitres;
  return (
    <ul className="flex flex-col gap-1 rounded-xl bg-surface-muted p-4 text-lg">
      <li>{refuel
        ? t("field.fuel.dispense.lastRefuel", { litres: Number(refuel.litres), at: new Date(refuel.at) })
        : t("field.fuel.dispense.noLastRefuel")}</li>
      {meter && <li>{reading
        ? t("field.fuel.dispense.lastReading", { value: Number(reading.value), unit: meter.unit, at: new Date(reading.at) })
        : t("field.fuel.dispense.noLastReading")}</li>}
      {typeof tank === "number" && <li>{t("field.fuel.dispense.tankSize", { tank })}</li>}
    </ul>
  );
}
