import { useState } from "react";
import { PenLine } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { CustomerRow, DeskTicketRecord, OpenTruckRecord } from "@karry/offline";
import { Button } from "@karry/ui";
import { keepPrintCopy } from "./deskTickets";
import type { PassOneEnvironment } from "./PassOne";
import { weighedKg } from "./passOneRules";
import { overrideOf, type PassTwoInput, type PassTwoResult } from "./passTwoRules";
import { signTicket } from "./signTicket";

/** Why the desk did not sign: no number left, the ticket signed already, or signing failed (try again). */
type Refusal = "no_number" | "closed" | "failed";

/** What signing needs from the second pass once it is ready: the weight, its photo and the check; null before. */
function secondPassOf(input: PassTwoInput, result: PassTwoResult | null) {
  const kg = weighedKg(input.weight);
  if (!result?.ready || kg === null) {
    return null;
  }

  return input.photo === null ? null : { kg, photo: input.photo, check: result.check };
}

/**
 * Signs the ticket (P3.5 slice 6b, ADR-0045 §12) once the second pass is ready: a weight, its photo and no refusal.
 * The desk says why it cannot sign: no number left (`online_only`), or the truck's ticket was signed already.
 */
export function TicketSigning({ environment, sale, input, onSigned }: {
  environment: PassOneEnvironment;
  sale: { open: OpenTruckRecord; customer: CustomerRow | null; result: PassTwoResult | null };
  input: PassTwoInput;
  /** The ticket signed, with its print copy. */
  onSigned: (ticket: DeskTicketRecord) => void;
}) {
  const { t } = useTranslation();
  const [signing, setSigning] = useState(false);
  const [refused, setRefused] = useState<Refusal | null>(null);
  const { open, customer } = sale;
  const second = secondPassOf(input, sale.result);

  const sign = async () => {
    if (second === null) {
      return;
    }

    setSigning(true);
    const at = new Date();
    const signed = await signTicket(
      { db: environment.db, userId: environment.userId, appVersion: environment.appVersion },
      { open, second: { kg: second.kg, photo: second.photo, at }, override: overrideOf(input) },
    ).catch(() => ({ refused: "failed" as const }));
    setSigning(false);
    if ("refused" in signed) {
      setRefused(signed.refused);
      return;
    }

    // The ticket is signed and in the outbox: its print copy, for the desk to print offline.
    const facts = { ticketId: signed.ticketId, commandId: signed.command.commandId, number: signed.number, secondKg: second.kg, signedAt: at };
    const source = { db: environment.db, userId: environment.userId, weighmaster: environment.weighmaster };
    onSigned(await keepPrintCopy(source, { open, customer, check: second.check }, facts));
  };

  return (
    <div className="flex flex-col gap-3">
      <Button disabled={second === null || signing} onClick={() => { void sign(); }} className="min-h-16 text-xl">
        <PenLine aria-hidden className="size-6" />
        {t("field.desk.sign")}
      </Button>
      {refused && <p role="alert" className="font-medium text-danger">{t(`field.desk.refusedSign.${refused}`)}</p>}
    </div>
  );
}
