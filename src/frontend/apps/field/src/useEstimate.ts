import { useEffect, useState } from "react";
import { estimateLitres, type Estimate } from "./fuelStock";
import type { FormEnvironment } from "./StartShift";

/** The tablet's estimate of the dip being typed, from the table in force on the site's day; null until there is a dip to read. */
export function useEstimate(environment: FormEnvironment, storageId: string, mm: number | undefined): Estimate | null {
  const { db, device } = environment;
  const now = environment.now ?? (() => new Date());
  const [estimate, setEstimate] = useState<Estimate | null>(null);
  useEffect(() => {
    if (mm === undefined) {
      return;
    }

    let active = true;
    void db.sites.get(device.siteId).then((site) => estimateLitres(db, { storageId, timeZone: site?.timeZone ?? "UTC", dipMm: mm, at: now() })).then((read) => {
      if (active) {
        setEstimate(read);
      }
    });
    return () => { active = false; };
    // The estimate follows the typed dip; the clock is not a reason to read again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [db, device.siteId, storageId, mm]);
  // Nothing to read while the typed dip is not a measure: the last estimate is not shown for it.
  return mm === undefined ? null : estimate;
}
