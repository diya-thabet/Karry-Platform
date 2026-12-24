/** A work order, or a machine without one. */
export interface PartsTarget {
  target: "order" | "machine";
  workOrderId: string;
  assetId: string;
}

export const targetInput = ({ target, workOrderId, assetId }: PartsTarget) =>
  target === "order" ? { workOrderId: workOrderId || null, assetId: null } : { workOrderId: null, assetId: assetId || null };
