import { useState } from "react";
import { PenLine } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import type { OpenTruckRecord } from "@karry/offline";
import { Button } from "@karry/ui";
import type { TicketNumber } from "./numberingRules";
import type { PassOneEnvironment } from "./PassOne";
import { weighedKg } from "./passOneRules";
import { overrideOf, type PassTwoInput } from "./passTwoRules";
import { signTicket } from "./signTicket";

/** Why the desk did not sign: no number left, the ticket signed already, or signing failed (try again). */
type Refusal = "no_number" | "closed" | "failed";

/** What signing needs from the second pass once it is ready: the weight, its photo, the override; null before. */
function secondPassOf(input: PassTwoInput, ready: boolean) {
  const kg = weighedKg(input.weight);
  if (!ready || kg === null) {
    return null;
  }

  return input.photo === null ? null : { kg, photo: input.photo };
}

/**
 * Signs the ticket (P3.5 slice 6b, ADR-0045 §12) once the second pass is ready: a weight, its photo and no refusal.
 * The desk says why it cannot sign: no number left (`online_only`), or the truck's ticket was signed already.
 */
export function TicketSigning({ environment, open, input, ready, onSigned }: {
  environment: PassOneEnvironment; open: OpenTruckRecord; input: PassTwoInput; ready: boolean; onSigned: (number: TicketNumber) => void;
}) {
  const { t } = useTranslation();
  const [signing, setSigning] = useState(false);
  const [refused, setRefused] = useState<Refusal | null>(null);
  const second = secondPassOf(input, ready);

  const sign = async () => {
    if (second === null) {
      return;
    }

    setSigning(true);
    const signed = await signTicket(
      { db: environment.db, userId: environment.userId, appVersion: environment.appVersion },
      { open, second: { ...second, at: new Date() }, override: overrideOf(input) },
    ).catch(() => ({ refused: "failed" as const }));
    setSigning(false);
    if ("refused" in signed) {
      setRefused(signed.refused);
    } else {
      onSigned(signed.number);
    }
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
