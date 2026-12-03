import { useState } from "react";
import { Undo2 } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { OutboxStatus } from "@karry/offline";
import { Button, StatusChip, TextAreaField, type Status } from "@karry/ui";
import type { RecentTicket } from "./deskTickets";
import { reasonMaxLength, signReversal } from "./reverseTicket";
import type { DeskSigning } from "./signTicket";

const chip: Record<OutboxStatus, Status> = { pending: "pending", waiting: "pending", confirmed: "pending", rejected: "error" };

/** Where a ticket's reversal stands on the desk: to send, sent (a controller decides in the portal), or refused. */
function ReversalState({ row }: { row: RecentTicket }) {
  const { t } = useTranslation();
  const { reversal, ticket } = row;
  if (!reversal || !ticket.reversal) {
    return null;
  }

  return (
    <div className="flex flex-col gap-1">
      <StatusChip status={chip[reversal.status]}>{t(`field.desk.reversalState.${reversal.status}`, { code: reversal.code ?? "" })}</StatusChip>
      <p className="text-sm text-text-muted">{t("field.desk.reversalReason", { reason: ticket.reversal.reason })}</p>
    </div>
  );
}

/** The reason and the weighmaster's signature of a reversal; offline as online. */
function ReverseForm({ signing, ticketId, onDone }: { signing: DeskSigning; ticketId: string; onDone: () => void }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState("");
  const [error, setError] = useState<string | null>(null);
  const sign = async () => {
    const signed = await signReversal(signing, { ticketId, reason }).catch(() => ({ refused: "failed" as const }));
    if ("refused" in signed) {
      setError(t(`field.desk.reverseRefused.${signed.refused}`));
      return;
    }

    onDone();
  };

  return (
    <form aria-label={t("field.desk.reverseTitle")} className="flex flex-col gap-2" onSubmit={(event) => { event.preventDefault(); void sign(); }}>
      <TextAreaField label={t("field.desk.reverseReason")} description={t("field.desk.reverseHint")} value={reason} maxLength={reasonMaxLength}
        error={error} required onChange={(event) => { setReason(event.currentTarget.value); setError(null); }} />
      <div className="flex flex-wrap gap-2">
        <Button type="submit">{t("field.desk.reverseSign")}</Button>
        <Button type="button" variant="secondary" onClick={onDone}>{t("field.desk.reverseCancel")}</Button>
      </div>
    </form>
  );
}

/**
 * A ticket's reversal at the desk (P3.6 slice 3, ADR-0051 §1): its state once asked for, else the action to ask for it,
 * with a reason, signed by the unlocked weighmaster. Not for a ticket the server refused: there is nothing to reverse.
 */
export function ReverseTicket({ signing, row }: { signing: DeskSigning; row: RecentTicket }) {
  const { t } = useTranslation();
  const [asking, setAsking] = useState(false);
  if (row.reversal) {
    return <ReversalState row={row} />;
  }

  if (row.status === "rejected") {
    return null;
  }

  return asking
    ? <ReverseForm signing={signing} ticketId={row.ticket.id} onDone={() => { setAsking(false); }} />
    : (
        <Button variant="secondary" className="self-start" onClick={() => { setAsking(true); }}>
          <Undo2 aria-hidden className="size-5" />
          {t("field.desk.reverse")}
        </Button>
      );
}
