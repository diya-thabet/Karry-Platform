import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import type { components } from "@karry/api-client";
import type { Status } from "@karry/ui";
import { useAccess, useApi } from "../app/api";

export type SalesOrder = components["schemas"]["OrderResponse"];
export type OrderInput = components["schemas"]["OrderInput"];

/** See orders and their progress (everyone who sells, weighs or controls). */
export const OrdersReadPermission = "sales.orders.read";

/** Write and change orders, mark them fulfilled, cancel them, set the tolerance (Tenant Admin, Commercial). */
export const OrdersManagePermission = "sales.orders.manage";

export const ordersKey = ["sales", "orders"] as const;
export const salesSettingsKey = ["sales", "settings"] as const;

/** The stored statuses the list filters on; "open" includes the orders in progress. */
export const orderStatuses = ["open", "fulfilled", "cancelled"] as const;

/** How an order's status shows. */
export const orderChip: Record<string, Status> = { open: "pending", in_progress: "pending", fulfilled: "ok", cancelled: "error" };

export interface OrderFilter { siteId?: string; status?: (typeof orderStatuses)[number] }

/** The company's orders, latest delivery window first. */
export function useOrders(filter: OrderFilter) {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: [...ordersKey, filter],
    queryFn: async () => (await api.GET("/api/v1/sales/orders", { params: { query: filter } })).data?.items ?? [],
    enabled: can(OrdersReadPermission),
  });
}

/** The company's over-delivery tolerance, in percent. */
export function useSalesSettings() {
  const api = useApi();
  const { can } = useAccess();
  return useQuery({
    queryKey: salesSettingsKey,
    queryFn: async () => (await api.GET("/api/v1/sales/settings")).data ?? null,
    enabled: can(OrdersReadPermission),
  });
}

/** A typed quantity as the API takes it ("12,5" → "12.5"), kept as text; null unless positive with at most 3 decimals. */
export function quantityText(text: string): string | null {
  const value = text.trim().replace(",", ".");
  return /^\d+(\.\d{1,3})?$/.test(value) && Number(value) > 0 ? value : null;
}

/** What delivered is of the ordered quantity, in percent (0 for an order of nothing). */
export function progressPercent(order: Pick<SalesOrder, "quantity" | "delivered">): number {
  const ordered = Number(order.quantity);
  return ordered > 0 ? Math.round((Number(order.delivered) / ordered) * 100) : 0;
}

/** Orders are read again after any change: their status and progress come from the server. */
function useOrdersRefresh() {
  const queryClient = useQueryClient();
  return () => queryClient.invalidateQueries({ queryKey: ordersKey });
}

export function useCreateOrder() {
  const api = useApi();
  const refresh = useOrdersRefresh();
  return useMutation({
    mutationFn: async (body: OrderInput) => (await api.POST("/api/v1/sales/orders", { body })).data,
    onSuccess: refresh,
  });
}

/** New terms on the version read (If-Match): another person's change since is a conflict. */
export function useChangeOrder(order: SalesOrder) {
  const api = useApi();
  const refresh = useOrdersRefresh();
  return useMutation({
    mutationFn: async (body: OrderInput) =>
      (await api.PUT("/api/v1/sales/orders/{orderId}", { params: { path: { orderId: order.id }, header: { "If-Match": order.version } }, body })).data,
    onSuccess: refresh,
  });
}

/** What a person decides on an open order: fulfilled, or cancelled with a reason. */
export type Closing = { action: "fulfil" } | { action: "cancel"; reason: string };

export function useCloseOrder(order: SalesOrder) {
  const api = useApi();
  const refresh = useOrdersRefresh();
  return useMutation({
    mutationFn: async (closing: Closing) => {
      const path = { params: { path: { orderId: order.id } } };
      return closing.action === "fulfil"
        ? (await api.POST("/api/v1/sales/orders/{orderId}/fulfil", path)).data
        : (await api.POST("/api/v1/sales/orders/{orderId}/cancel", { ...path, body: { reason: closing.reason.trim() } })).data;
    },
    onSuccess: refresh,
  });
}

export function useSetTolerance() {
  const api = useApi();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (percent: string) => (await api.PUT("/api/v1/sales/settings/order-tolerance", { body: { orderTolerancePercent: percent } })).data,
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: salesSettingsKey });
      await queryClient.invalidateQueries({ queryKey: ordersKey });
    },
  });
}
