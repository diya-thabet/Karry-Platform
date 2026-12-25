import { useQuery } from "@tanstack/react-query";
import { useRef } from "react";
import { ApiError, type ApiClient, type components } from "@karry/api-client";
import type { useTranslation } from "@karry/i18n";
import { useApi } from "../app/api";

export type Notice = components["schemas"]["NotificationResponse"];
type TFunction = ReturnType<typeof useTranslation>["t"];

export const noticesKey = ["notifications", "mine"] as const;

/** The bell and the list ask again this often (ADR-0039 §3); an unchanged list is a 304. */
export const noticesPollMs = 30_000;

/** The notice types the portal writes in words (ADR-0039 §2). */
export const noticeTypes = ["review.rejected", "review.escalated", "asset.unsafe", "integrity.fraud_suspected", "integrity.missing_end", "fuel.tank_variance", "report.monthly", "notifications.messages_blocked", "maintenance.part_to_order", "maintenance.order_overdue", "maintenance.work_scheduled", "maintenance.work_to_verify", "maintenance.service_due", "maintenance.breakdown_reported"] as const;

/** The portal's pages a notice may open; another link (a tablet's page) is not followed here. */
const portalPages = ["/review", "/assets/holds", "/assets/integrity", "/reports", "/settings/plan", "/maintenance/alerts", "/maintenance/work-orders"] as const;

/** The page a notice opens in the portal, or null when it belongs to another app (the tablet's history). */
export function portalLink(link: string): (typeof portalPages)[number] | null {
  return portalPages.find((page) => page === link) ?? null;
}

type NoticeWords = (t: TFunction, notice: Notice) => string;

/** How each type of notice is written, from the values it carries. */
const words: Record<(typeof noticeTypes)[number], NoticeWords> = {
  "review.rejected": (t, { parameters: p }) =>
    t("portal.notice.review.rejected", { reason: t(`portal.review.reason.${p.reasonCode ?? "other"}`, { defaultValue: p.reasonCode ?? "" }) }),
  "review.escalated": (t, notice) => t("portal.notice.review.escalated", { dueAt: new Date(notice.parameters.dueAt ?? notice.createdAt) }),
  "asset.unsafe": (t) => t("portal.notice.asset.unsafe"),
  "integrity.fraud_suspected": (t) => t("portal.notice.integrity.fraud_suspected"),
  "integrity.missing_end": (t) => t("portal.notice.integrity.missing_end"),
  "fuel.tank_variance": (t) => t("portal.notice.fuel.tank_variance"),
  "report.monthly": (t, { parameters: p }) => t("portal.notice.report.monthly", { month: p.month ?? "" }),
  "maintenance.part_to_order": (t, { parameters: p }) => t("portal.notice.maintenance.part_to_order", { machine: p.assetCode ?? "", date: p.orderBy ?? "" }),
  "maintenance.order_overdue": (t, { parameters: p }) => t("portal.notice.maintenance.order_overdue", { machine: p.assetCode ?? "", date: p.orderBy ?? "" }),
  "maintenance.work_scheduled": (t, { parameters: p }) => t("portal.notice.maintenance.work_scheduled", { number: p.number ?? "", machine: p.assetCode ?? "" }),
  "maintenance.breakdown_reported": (t, { parameters: p }) => t("portal.notice.maintenance.breakdown_reported", { number: p.number ?? "", machine: p.assetCode ?? "" }),
  "maintenance.service_due": (t, { parameters: p }) => t("portal.notice.maintenance.service_due", { number: p.number ?? "", machine: p.assetCode ?? "" }),
  "maintenance.work_to_verify": (t, { parameters: p }) => t("portal.notice.maintenance.work_to_verify", { number: p.number ?? "", machine: p.assetCode ?? "" }),
  "notifications.messages_blocked": (t, { parameters: p }) =>
    p.reason === "over_quota" ? t("portal.notice.notifications.messages_blocked.over_quota") : t("portal.notice.notifications.messages_blocked.undelivered"),
};

/** A notice in the reader's words, from its type and the values it carries (never a sentence stored on the server). */
export function noticeText(t: TFunction, notice: Notice): string {
  const write = (words as Partial<Record<string, NoticeWords>>)[notice.type];
  return write ? write(t, notice) : t("portal.notice.other");
}

interface MyNotices {
  items: Notice[];
  unread: number;
}

async function fetchMyNotices(api: ApiClient, known: string | undefined): Promise<{ data: MyNotices; etag: string | null }> {
  const { data, response } = await api.GET("/api/v1/notifications/mine", { headers: known ? { "If-None-Match": known } : {} });
  return { data: { items: data?.items ?? [], unread: Number(data?.unread ?? 0) }, etag: response.headers.get("ETag") };
}

const isNotModified = (error: unknown) => error instanceof ApiError && error.status === 304;

/**
 * The signed-in person's notifications and unread count (ADR-0039 §3), asked again every 30 s with the last answer's
 * `ETag`; a 304 keeps what is on screen (the API client throws on it, so it is caught here first).
 */
export function useMyNotices() {
  const api = useApi();
  const last = useRef<{ etag: string; data: MyNotices } | null>(null);
  return useQuery({
    queryKey: noticesKey,
    queryFn: async () => {
      try {
        const { data, etag } = await fetchMyNotices(api, last.current?.etag);
        last.current = etag ? { etag, data } : null;
        return data;
      } catch (error) {
        if (last.current && isNotModified(error)) {
          return last.current.data;
        }

        throw error;
      }
    },
    refetchInterval: noticesPollMs,
  });
}

export type NoticeRule = components["schemas"]["NoticeRuleView"];
export type NoticePreference = components["schemas"]["NoticePreferenceResponse"];

/** Switch the company's notice rules (ADR-0039 §2): a company administrator's, with a recent sign-in to switch one off. */
export const NoticeRulesManagePermission = "notifications.rules.manage";

export const noticeRulesKey = ["notifications", "rules"] as const;
export const noticePreferencesKey = ["notifications", "preferences"] as const;

/** A notice type's short name, for the lists of rules and choices (the sentences are `noticeText`'s). */
export function noticeTypeName(t: TFunction, type: string): string {
  return t(`portal.noticeType.${type}`, { defaultValue: type });
}

/** The company's notice rules: each type, on or off, its channels, who switched it last. */
export function useNoticeRules() {
  const api = useApi();
  return useQuery({
    queryKey: noticeRulesKey,
    queryFn: async () => (await api.GET("/api/v1/notifications/rules")).data ?? [],
  });
}

/** The signed-in person's channel choices: for each type, the channels they may turn off (digest, push). */
export function useNoticePreferences() {
  const api = useApi();
  return useQuery({
    queryKey: noticePreferencesKey,
    queryFn: async () => (await api.GET("/api/v1/notifications/preferences")).data ?? [],
  });
}
