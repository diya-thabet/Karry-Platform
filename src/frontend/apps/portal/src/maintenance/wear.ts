import { useQuery } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import { useApi } from "../app/api";
import type { FittedPart } from "./installed";

export type Trajectory = components["schemas"]["TrajectoryResponse"];

export function useTrajectory({ installation }: { installation: string }) {
  const api = useApi();
  return useQuery({
    queryKey: ["maintenance", "trajectory", installation],
    queryFn: async () => (await api.GET("/api/v1/maintenance/components/{installationId}/trajectory", { params: { path: { installationId: installation } } })).data ?? null,
  });
}

/** A part still on the machine with the days it has left, or why that cannot be told. */
export interface LifeRow {
  part: FittedPart;
  days: number | null;
  why: string | null;
}

/** The parts still on the machine, the soonest first; those with no figure last. */
export function lifeRows(parts: readonly FittedPart[]): LifeRow[] {
  return parts
    .filter((part) => !part.removal)
    .map((part) => {
      const days = part.remaining?.limiting?.days;
      return { part, days: days == null ? null : Number(days), why: part.remaining?.estimates.find((estimate) => estimate.why)?.why ?? null };
    })
    .sort((a, b) => (a.days ?? Number.MAX_SAFE_INTEGER) - (b.days ?? Number.MAX_SAFE_INTEGER));
}

const dayNumber = (value: string) => Date.parse(`${value}T00:00:00Z`) / 86_400_000;

export interface Segment {
  from: { x: number; y: number };
  to: { x: number; y: number };
  estimated: boolean;
}

export interface Drawing {
  width: number;
  height: number;
  history: Segment[];
  projection: Segment | null;
  ratingY: number;
  orderX: number | null;
}

/** Where each thing of a chart is drawn; time runs from the reading side. */
export function drawing(wear: Trajectory, rightToLeft: boolean): Drawing {
  const width = 600;
  const height = 200;
  const first = dayNumber(wear.points[0]?.day ?? wear.today);
  const last = Math.max(first + 1, ...[wear.today, wear.projectedEnd, wear.orderBy].map((day) => (day ? dayNumber(day) : first)));
  const top = Number(wear.rating) * 1.1;
  const x = (day: string) => {
    const along = (Math.max(first, Math.min(last, dayNumber(day))) - first) / (last - first);
    return (rightToLeft ? 1 - along : along) * width;
  };
  const y = (used: number) => height - (Math.min(used, top) / top) * height;
  const at = wear.points.map((point) => ({ x: x(point.day), y: y(Number(point.used)), estimated: point.estimated }));
  const history = at.slice(1).map((to, i) => ({ from: at[i] ?? to, to, estimated: to.estimated }));
  const now = at.at(-1);
  return {
    width,
    height,
    history,
    projection: now && wear.projectedEnd ? { from: now, to: { x: x(wear.projectedEnd), y: y(Number(wear.rating)) }, estimated: false } : null,
    ratingY: y(Number(wear.rating)),
    orderX: wear.orderBy ? x(wear.orderBy) : null,
  };
}
