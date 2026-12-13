import { useQuery } from "@tanstack/react-query";
import { useAccess, useApi } from "../app/api";
import type { ShiftEntry } from "../verification/queue";
import { EntriesReadPermission } from "../verification/queue";

export interface ShiftReading {
  value: number | string;
  at: string;
}

/** Each meter's latest reading among shift entries: an ended entry's end, a running one's start. */
export function latestPerMeter(entries: ShiftEntry[]): Map<string, ShiftReading> {
  const latest = new Map<string, ShiftReading>();
  for (const entry of entries) {
    const reading = { value: entry.endValue ?? entry.startValue, at: entry.endedAt ?? entry.startedAt };
    const known = latest.get(entry.meterId);
    if (!known || new Date(reading.at) > new Date(known.at)) {
      latest.set(entry.meterId, reading);
    }
  }

  return latest;
}

/**
 * The machine's latest readings from its shifts (W-8), shown beside the office's own reading, which shifts do not move.
 * Null for someone who may not read shift entries.
 */
export function useShiftReadings(assetId: string): Map<string, ShiftReading> | null {
  const api = useApi();
  const { can } = useAccess();
  const allowed = can(EntriesReadPermission);
  const entries = useQuery({
    queryKey: ["fieldops", "entries", "latest", assetId],
    queryFn: async () => (await api.GET("/api/v1/fieldops/entries", { params: { query: { assetId, limit: 20 } } })).data?.items ?? [],
    enabled: allowed,
  });
  return allowed ? latestPerMeter(entries.data ?? []) : null;
}
