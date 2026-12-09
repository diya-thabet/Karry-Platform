import { useState, type ReactNode } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import { unlockReceiver, type ReceiverFailure } from "./fuelReceiver";
import type { FormEnvironment } from "./StartShift";
import type { Session } from "./unlock";

/** What the receiver's step can say went wrong: the unlock's reasons, or that the fuel could not be kept on the tablet. */
type Failure = ReceiverFailure | "save";

function FailureText({ failure }: { failure: Failure }) {
  const { t } = useTranslation();
  const texts: Record<"same_person" | "save", string> = { same_person: t("field.fuel.receiver.samePerson"), save: t("field.fuel.dispense.failed") };
  return <p role="alert" className="font-medium text-danger">{failure === "same_person" || failure === "save" ? texts[failure] : t(`field.unlock.failure.${failure}`)}</p>;
}

/**
 * The second signature of a refuel (US-P3-FUEL-03, ADR-0052): the person who receives the fuel unlocks on this tablet
 * with their own employee ID and PIN, and that is their signature. `onReceiver` signs and keeps the record for them and
 * says whether it could; the PIN is cleared after every attempt, the ID stays.
 */
export function ReceiverStep({ environment, summary, onReceiver, onBack }: {
  environment: FormEnvironment;
  /** What the receiver is signing for: the machine and the litres. */
  summary: ReactNode;
  onReceiver: (receiver: Session) => Promise<boolean>;
  onBack: () => void;
}) {
  const { t } = useTranslation();
  const [employeeId, setEmployeeId] = useState("");
  const [pin, setPin] = useState("");
  const [failure, setFailure] = useState<Failure | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async () => {
    setBusy(true);
    setFailure(null);
    const receiver = await unlockReceiver(environment.db, environment.session, { employeeId, pin }, environment.send);
    const refusal = typeof receiver === "string" ? receiver : (await onReceiver(receiver)) ? null : "save";
    if (refusal !== null) {
      setPin("");
      setFailure(refusal);
      setBusy(false);
    }
  };

  return (
    <form className="flex flex-col gap-5" onSubmit={(event) => { event.preventDefault(); void submit(); }}>
      <h2 className="text-2xl font-semibold">{t("field.fuel.receiver.title")}</h2>
      <p className="text-text-muted">{t("field.fuel.receiver.intro")}</p>
      {summary}
      <TextField label={t("field.unlock.employeeId")} value={employeeId} onChange={(e) => { setEmployeeId(e.target.value); }}
        required autoCapitalize="characters" autoComplete="off" spellCheck={false} className="font-mono uppercase" />
      <TextField label={t("field.unlock.pin")} value={pin} onChange={(e) => { setPin(e.target.value); }}
        required type="password" inputMode="numeric" autoComplete="off" maxLength={12} className="font-mono tracking-widest" />
      {failure !== null && <FailureText failure={failure} />}
      <Button type="submit" block disabled={busy} className="min-h-16 text-xl">{busy ? t("field.unlock.busy") : t("field.fuel.receiver.sign")}</Button>
      <Button variant="secondary" disabled={busy} onClick={onBack}>{t("field.fuel.back")}</Button>
    </form>
  );
}
