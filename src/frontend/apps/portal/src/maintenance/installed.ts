import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useToast } from "@karry/ui";
import { useTranslation } from "@karry/i18n";
import { useApi } from "../app/api";
import { metersKey, readingText, type Meter } from "../assets/api";

export type FittedPart = components["schemas"]["FittedPartResponse"];
export type FitInput = components["schemas"]["InstallInput"];
export type TakeOffInput = components["schemas"]["RemoveInput"];

export const InstallationsReadPermission = "maintenance.installations.read";
export const InstallationsManagePermission = "maintenance.installations.manage";

export const removalReasons = ["worn", "failure", "preventive"] as const;

/** The machine whose parts are asked for. */
interface Machine { id: string }

export const fittedKey = (assetId: string) => ["maintenance", "fitted", assetId] as const;

/** What is on the machine and what has been, newest first. */
export function useFittedParts({ id: assetId }: Machine) {
  const api = useApi();
  return useQuery({
    queryKey: fittedKey(assetId),
    queryFn: async () => (await api.GET("/api/v1/maintenance/assets/{assetId}/components", { params: { path: { assetId } } })).data ?? null,
  });
}

/** The machine's meters a part's life can be counted in: hours and km, not the ones taken out for good. */
export function useCountingMeters({ id: assetId }: Machine): Meter[] {
  const api = useApi();
  const meters = useQuery({
    queryKey: metersKey(assetId),
    queryFn: async () => (await api.GET("/api/v1/assets/{assetId}/meters", { params: { path: { assetId } } })).data?.items ?? [],
  });
  return (meters.data ?? []).filter((meter) => meter.status !== "replaced" && (meter.kind === "hours" || meter.kind === "km"));
}

/**
 * The meters as typed for one moment. Until one is typed in, it shows the meter's last reading, which the person
 * checks against the machine.
 */
export function useReadings(meters: readonly Meter[]) {
  const [typed, setTyped] = useState<Record<string, string>>({});
  const text = (meter: Meter) => typed[meter.id] ?? String(meter.lastValue);
  const values = meters.map((meter) => ({ meter, text: text(meter), value: readingText(text(meter)) }));
  return {
    values,
    set: (meterId: string, value: string) => { setTyped((current) => ({ ...current, [meterId]: value })); },
    valid: values.every((entry) => entry.text.trim() === "" || entry.value !== null),
    /** What is sent: the meters that have a figure. */
    sent: values.flatMap((entry) => (entry.value === null ? [] : [{ meterId: entry.meter.id, value: entry.value }])),
  };
}

/** Refreshes the machine's parts and says what was done. */
function useDone({ id: assetId }: Machine, message: string, done: () => void) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const toast = useToast();
  return async () => {
    await queryClient.invalidateQueries({ queryKey: fittedKey(assetId) });
    toast({ status: "ok", title: t(message) });
    done();
  };
}

export function useFit(machine: Machine, done: () => void) {
  const api = useApi();
  const onSuccess = useDone(machine, "portal.installed.fitted", done);
  return useMutation({
    mutationFn: async (body: FitInput) => (await api.POST("/api/v1/maintenance/assets/{assetId}/components", { params: { path: { assetId: machine.id } }, body })).data,
    onSuccess,
  });
}

export function useTakeOff(part: FittedPart, done: () => void) {
  const api = useApi();
  const onSuccess = useDone({ id: part.part.assetId }, "portal.installed.takenOff", done);
  return useMutation({
    mutationFn: async (body: TakeOffInput) =>
      (await api.POST("/api/v1/maintenance/components/{installationId}/removal", { params: { path: { installationId: part.id } }, body })).data,
    onSuccess,
  });
}

/** An amount of money as typed, with up to three decimals (the dinar); null when it is not one. */
export function moneyText(text: string): string | null {
  const value = text.trim().replace(/\s/g, "").replace(",", ".");
  return /^\d{1,9}(\.\d{1,3})?$/.test(value) ? value : null;
}

/** How much of its rated life a removed part gave, in percent: the unit it went furthest in. Null when none compares. */
export function ratedShare(fitted: FittedPart): number | null {
  const achieved = fitted.removal?.achieved ?? [];
  const shares = fitted.part.ratedLives.flatMap((rated) =>
    achieved.filter((life) => life.unit === rated.unit).map((life) => (Number(life.amount) / Number(rated.amount)) * 100));
  return shares.length === 0 ? null : Math.round(Math.max(...shares));
}
