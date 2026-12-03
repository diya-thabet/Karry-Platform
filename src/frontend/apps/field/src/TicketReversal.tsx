import { useState } from "react";
import { Scale, Undo2 } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { OutboxStatus } from "@karry/offline";
import { Button, StatusChip, TextAreaField, type Status } from "@karry/ui";
import type { RecentTicket, ReversalView } from "./deskTickets";
import { reasonMaxLength, signReversal } from "./reverseTicket";
import type { DeskSigning } from "./signTicket";

const chip: Record<OutboxStatus, Status> = { pending: "pending", waiting: "pending", confirmed: "pending", rejected: "error" };

const decided: Record<"effective" | "declined", Status> = { effective: "ok", declined: "warning" };

/** Starts the corrected ticket of a reversed one: a new weighing of the same truck (P3.6 slice 5, ADR-0051 §3). */
export type CorrectTicket = (row: RecentTicket) => void;

/** The controller's decision once the desk pulled it; until then, where the reversal's command stands. */
function ReversalChip({ reversal }: { reversal: ReversalView }) {
  const { t } = useTranslation();
  const decision = reversal.decision?.status;
  if (decision === "effective" || decision === "declined") {
    return <StatusChip status={decided[decision]}>{t(`field.desk.reversalDecision.${decision}`)}</StatusChip>;
  }

  return <StatusChip status={chip[reversal.status]}>{t(`field.desk.reversalState.${reversal.status}`, { code: reversal.code ?? "" })}</StatusChip>;
}

/**
 * Where a ticket's reversal stands on the desk: to send, sent (a controller decides in the portal), refused, then
 * countersigned or declined (with the controller's reason). Once countersigned, the corrected ticket may be weighed.
 */
function ReversalState({ row, onCorrect }: { row: RecentTicket; onCorrect: CorrectTicket }) {
  const { t } = useTranslation();
  const { reversal, ticket } = row;
  if (!reversal || !ticket.reversal) {
    return null;
  }

  const { decision } = reversal;
  return (
    <div className="flex flex-col gap-1">
      <ReversalChip reversal={reversal} />
      <p className="text-sm text-text-muted">{t("field.desk.reversalReason", { reason: ticket.reversal.reason })}</p>
      {decision?.status === "declined" && decision.declineReason && <p className="text-sm">{t("field.desk.reversalDeclined", { reason: decision.declineReason })}</p>}
      {decision?.status === "effective" && !reversal.corrected && (
        <Button variant="secondary" className="self-start" onClick={() => { onCorrect(row); }}>
          <Scale aria-hidden className="size-5" />
          {t("field.desk.correct")}
        </Button>
      )}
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
 * A ticket's reversal at the desk (P3.6 slices 3 and 5, ADR-0051): its state once asked for, else the action to ask for
 * it, with a reason, signed by the unlocked weighmaster; asked again once a controller declined it. Not for a ticket the
 * server refused: there is nothing to reverse.
 */
export function ReverseTicket({ signing, row, onCorrect }: { signing: DeskSigning; row: RecentTicket; onCorrect: CorrectTicket }) {
  const { t } = useTranslation();
  const [asking, setAsking] = useState(false);
  const declined = row.reversal?.decision?.status === "declined";
  if (row.reversal && !declined) {
    return <ReversalState row={row} onCorrect={onCorrect} />;
  }

  if (row.status === "rejected") {
    return null;
  }

  return (
    <>
      {declined && <ReversalState row={row} onCorrect={onCorrect} />}
      {asking
        ? <ReverseForm signing={signing} ticketId={row.ticket.id} onDone={() => { setAsking(false); }} />
        : (
            <Button variant="secondary" className="self-start" onClick={() => { setAsking(true); }}>
              <Undo2 aria-hidden className="size-5" />
              {t("field.desk.reverse")}
            </Button>
          )}
    </>
  );
}
