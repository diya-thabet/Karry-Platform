import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, Dialog, EmptyState, PageHeader, SelectField, StatusChip, TextAreaField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { Trail } from "../shell/Trail";
import { reversalChip, ReversalsCountersignPermission, useDecision, useReversals, type Reversal, type ReversalFilter } from "./reversals";
import { ticketNumber, useTicket } from "./tickets";

const link = "font-semibold text-primary underline-offset-4 hover:underline";
const statuses = ["pending", "effective", "declined"] as const;

/** The reversed ticket by its number, linked to its page. */
function TicketLink({ ticketId }: { ticketId: string }) {
  const ticket = useTicket(ticketId);
  return (
    <Link to="/weighbridge/tickets/$ticketId" params={{ ticketId }} className={link} translate="no">
      {ticket.data ? ticketNumber(ticket.data) : "…"}
    </Link>
  );
}

/**
 * A controller's decision (ADR-0051 §2): countersigning makes the reversal effective, and the ticket and its reversal
 * then weigh nothing; declining keeps the ticket, with a reason. Either asks for a recent sign-in, and neither weighmaster
 * involved may make it (the server refuses).
 */
function DecisionDialog({ reversal, action, onClose }: { reversal: Reversal; action: "countersign" | "decline"; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const ticket = useTicket(reversal.ticketId);
  const [reason, setReason] = useState("");
  const decision = useDecision(reversal);
  const number = ticket.data ? ticketNumber(ticket.data) : "…";
  const decide = () => {
    decision.mutate(action === "countersign" ? { action } : { action, reason }, {
      onSuccess: () => { toast({ status: "ok", title: t(`portal.reversals.done.${action}`) }); onClose(); },
    });
  };

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { onClose(); } }}
      title={t(`portal.reversals.${action}Title`, { number })}
      description={t(`portal.reversals.${action}Hint`, { reason: reversal.reason })}
      closeLabel={t("common.close")}
      footer={(
        <>
          <Button variant="secondary" onClick={onClose}>{t("portal.reversals.cancel")}</Button>
          <Button loading={decision.isPending} disabled={action === "decline" && reason.trim() === ""} onClick={decide}>
            {t(`portal.reversals.${action}`)}
          </Button>
        </>
      )}
    >
      {action === "decline" && (
        <TextAreaField label={t("portal.reversals.declineReason")} value={reason} maxLength={500} onChange={(event) => { setReason(event.currentTarget.value); }} />
      )}
    </Dialog>
  );
}

/** The two decisions on a pending reversal, for a person who may make them. */
function Decide({ reversal, choose }: { reversal: Reversal; choose: (action: "countersign" | "decline") => void }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  if (reversal.status !== "pending" || !can(ReversalsCountersignPermission)) {
    return null;
  }

  return (
    <div className="flex flex-wrap gap-2">
      <Button onClick={() => { choose("countersign"); }}>{t("portal.reversals.countersign")}</Button>
      <Button variant="secondary" onClick={() => { choose("decline"); }}>{t("portal.reversals.decline")}</Button>
    </div>
  );
}

/**
 * Ticket reversals (P3.6 slice 4, ADR-0051): asked for at the desks, waiting for a controller, then countersigned or
 * declined. Pending first: they are the controller's work.
 */
export function ReversalsPage() {
  const { t, i18n } = useTranslation();
  const [status, setStatus] = useState<NonNullable<ReversalFilter["status"]>>("pending");
  const [deciding, setDeciding] = useState<{ reversal: Reversal; action: "countersign" | "decline" } | null>(null);
  const reversals = useReversals({ status });
  const when = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(value));

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/weighbridge", label: t("portal.tickets.title") }]} />}
        title={t("portal.reversals.title")}
        description={t("portal.reversals.description")}
      />
      <Card>
        <div className="flex flex-col gap-4">
          <div className="max-w-xs">
            <SelectField label={t("portal.reversals.status")} value={status}
              options={statuses.map((value) => ({ value, label: t(`portal.reversals.state.${value}`) }))}
              onValueChange={(value) => { setStatus(value as typeof status); }} />
          </div>
          <DataTable<Reversal>
            caption={t("portal.reversals.title")}
            rows={reversals.data ?? []}
            rowKey={(reversal) => reversal.id}
            loading={reversals.isPending}
            empty={<EmptyState title={t(`portal.reversals.empty.${status}`)} />}
            columns={[
              { key: "ticket", header: t("portal.reversals.ticket"), cell: (reversal) => <TicketLink ticketId={reversal.ticketId} /> },
              { key: "requested", header: t("portal.reversals.requestedAt"), cell: (reversal) => when(reversal.requestedAt) },
              { key: "reason", header: t("portal.reversals.reason"), cell: (reversal) => reversal.reason },
              { key: "status", header: t("portal.reversals.status"), cell: (reversal) => <StatusChip status={reversalChip[reversal.status] ?? "pending"}>{t(`portal.reversals.state.${reversal.status}`)}</StatusChip> },
              { key: "decide", header: t("portal.reversals.decision"), cell: (reversal) => <Decide reversal={reversal} choose={(action) => { setDeciding({ reversal, action }); }} /> },
            ]}
          />
        </div>
      </Card>
      {deciding && <DecisionDialog key={deciding.reversal.id} reversal={deciding.reversal} action={deciding.action} onClose={() => { setDeciding(null); }} />}
    </div>
  );
}
