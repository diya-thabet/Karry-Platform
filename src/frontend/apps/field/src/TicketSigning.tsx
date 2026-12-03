import { useState } from "react";
import { PenLine } from "lucide-react";
import { intlLocale, useTranslation } from "@karry/i18n";
import type { CustomerRow, DeskTicketRecord, OpenTruckRecord } from "@karry/offline";
import { Button } from "@karry/ui";
import { CustomerSigning, type SignedFor } from "./CustomerSigning";
import { keepPrintCopy } from "./deskTickets";
import type { PassOneEnvironment } from "./PassOne";
import { weighedKg } from "./passOneRules";
import { overrideOf, type PassTwoInput, type PassTwoResult } from "./passTwoRules";
import { signTicket, type CustomerSignature } from "./signTicket";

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

/** Who the customer's signature is for: the driver, else the customer; the truck and the net in the person's language. */
function useSignedFor(sale: { open: OpenTruckRecord; customer: CustomerRow | null; result: PassTwoResult | null }): SignedFor {
  const { i18n } = useTranslation();
  const net = sale.result?.check.net ?? null;
  return {
    name: sale.open.driver ?? sale.customer?.legalName ?? null, plate: sale.open.plate,
    net: net === null ? null : new Intl.NumberFormat(intlLocale(i18n.language)).format(net),
  };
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
  const [customerSignature, setCustomerSignature] = useState<CustomerSignature | null>(null);
  const signedFor = useSignedFor(sale);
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
      { open, second: { kg: second.kg, photo: second.photo, at }, override: overrideOf(input), customerSignature },
    ).catch(() => ({ refused: "failed" as const }));
    setSigning(false);
    if ("refused" in signed) {
      setRefused(signed.refused);
      return;
    }

    // The ticket is signed and in the outbox: its print copy, for the desk to print offline.
    const facts = { ticketId: signed.ticketId, commandId: signed.command.commandId, number: signed.number, secondKg: second.kg, signedAt: at, customerSigned: customerSignature !== null };
    const source = { db: environment.db, userId: environment.userId, weighmaster: environment.weighmaster };
    onSigned(await keepPrintCopy(source, { open, customer, check: second.check }, facts));
  };

  return (
    <div className="flex flex-col gap-3">
      <CustomerSigning signedFor={signedFor} signature={customerSignature} onChange={setCustomerSignature} />
      <Button disabled={second === null || signing} onClick={() => { void sign(); }} className="min-h-16 text-xl">
        <PenLine aria-hidden className="size-6" />
        {t("field.desk.sign")}
      </Button>
      {refused && <p role="alert" className="font-medium text-danger">{t(`field.desk.refusedSign.${refused}`)}</p>}
    </div>
  );
}
