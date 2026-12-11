import { useQuery } from "@tanstack/react-query";
import { intlLocale, useTranslation } from "@karry/i18n";
import { DataTable, EmptyState, PageHeader, StatusChip, type Status } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { Trail } from "../shell/Trail";
import { NoticeRulesManagePermission } from "./api";

const chips: Record<string, Status> = { sent: "ok", delivered: "ok", pending: "pending", failed: "error" };

/** The reasons a message is not on a phone that have words of their own; another code says only that it failed. */
const reasons = ["no_number", "not_configured", "over_quota", "provider_failed"];

/**
 * The company's phone messages (US-P3-NOT-01 AC3): to whom each alert went, by which channel, and what became of it, so
 * a message that never arrived is seen rather than assumed.
 */
export function MessagesPage() {
  const { t } = useTranslation();
  const { loaded, can } = useAccess();

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }]} />}
        title={t("portal.messages.title")}
        description={t("portal.messages.description")}
      />
      {loaded && (can(NoticeRulesManagePermission)
        ? <Messages />
        : <EmptyState title={t("portal.messages.noAccess")}>{t("portal.messages.noAccessHint")}</EmptyState>)}
    </div>
  );
}

function Messages() {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const messages = useQuery({ queryKey: ["phone-messages"], queryFn: async () => (await api.GET("/api/v1/notifications/messages")).data ?? [] });
  const people = useQuery({
    queryKey: ["phone-messages", "people"],
    enabled: can("identity.users.read"),
    queryFn: async () => (await api.GET("/api/v1/identity/users", { params: { query: { limit: 200 } } })).data?.items ?? [],
  });
  const names = new Map((people.data ?? []).map((user) => [user.id, `${user.firstName} ${user.lastName}`.trim()]));
  const at = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "short", timeStyle: "short" });

  return (
    <DataTable
      caption={t("portal.messages.title")}
      rows={messages.data ?? []}
      rowKey={(message) => message.id}
      loading={messages.isPending}
      empty={<EmptyState title={t("portal.messages.none")}>{t("portal.messages.noneHint")}</EmptyState>}
      columns={[
        { key: "when", header: t("portal.messages.when"), cell: (message) => at.format(new Date(message.createdAt)) },
        { key: "person", header: t("portal.messages.person"), cell: (message) => names.get(message.recipientId) ?? t("portal.messages.unknownPerson") },
        { key: "channel", header: t("portal.messages.channel"), cell: (message) => (message.channel === "sms" ? "SMS" : "WhatsApp") },
        {
          key: "status",
          header: t("portal.messages.status"),
          cell: (message) => (
            <div className="flex flex-col items-start gap-1">
              <StatusChip status={chips[message.status] ?? "pending"}>{t(`portal.messages.status.${message.status}`, { defaultValue: message.status })}</StatusChip>
              {message.error && reasons.includes(message.error) && <span className="text-sm text-text-muted">{t(`portal.messages.error.${message.error}`)}</span>}
            </div>
          ),
        },
        { key: "text", header: t("portal.messages.text"), cell: (message) => <span dir="auto">{message.text}</span> },
      ]}
    />
  );
}
