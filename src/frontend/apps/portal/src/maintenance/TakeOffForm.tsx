import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, SelectField, TextField } from "@karry/ui";
import { localInstant, readingText } from "../assets/api";
import { removalReasons, useCountingMeters, useTakeOff, useReadings, type FittedPart, type TakeOffInput } from "./installed";
import { ReadingFields } from "./ReadingFields";

/** The removal as typed: what is sent, and which fields are wrong. */
function useTakeOffDraft() {
  const [removedAt, setRemovedAt] = useState("");
  const [reason, setReason] = useState<string>(removalReasons[0]);
  const [wear, setWear] = useState("");
  const at = removedAt === "" ? null : localInstant(removedAt);
  const wearMm = wear.trim() === "" ? null : readingText(wear);
  const wrong = { removedAt: removedAt !== "" && at === null, wear: wear.trim() !== "" && wearMm === null };
  const body: TakeOffInput = { removedAt: at, reason, wearMm };
  return { removedAt, setRemovedAt, reason, setReason, wear, setWear, wrong, ready: !wrong.removedAt && !wrong.wear, body };
}

/** Takes a part off, with why and the meters at that moment; the API works out how long it lasted. */
export function TakeOffForm({ fitted, close }: { fitted: FittedPart; close: () => void }) {
  const { t } = useTranslation();
  const meters = useCountingMeters({ id: fitted.part.assetId });
  // The meters read at the fitting are the ones the life is counted on.
  const readings = useReadings(meters.filter((meter) => fitted.part.readings.some((read) => read.meterId === meter.id)));
  const off = useTakeOffDraft();
  const save = useTakeOff(fitted, close);
  const title = t("portal.installed.takeOffNamed", { part: fitted.part.partName, position: fitted.part.position });

  return (
    <form noValidate aria-label={title} className="grid items-end gap-4 md:grid-cols-2" onSubmit={(event) => {
      event.preventDefault();
      if (off.ready && readings.valid) {
        save.mutate({ ...off.body, readings: readings.sent });
      }
    }}>
      <h3 className="font-semibold md:col-span-2">{title}</h3>
      <SelectField label={t("portal.installed.reason")} value={off.reason} onValueChange={off.setReason}
        options={removalReasons.map((code) => ({ value: code, label: t(`portal.installed.reason.${code}`) }))} />
      <TextField type="datetime-local" label={t("portal.installed.removedOn")} description={t("portal.installed.nowIfEmpty")} value={off.removedAt}
        error={off.wrong.removedAt ? t("portal.installed.timeInvalid") : undefined} onChange={(event) => { off.setRemovedAt(event.currentTarget.value); }} />
      <ReadingFields readings={readings} />
      <TextField label={t("portal.installed.wear")} inputMode="decimal" value={off.wear}
        error={off.wrong.wear ? t("portal.assets.readingInvalid") : undefined} onChange={(event) => { off.setWear(event.currentTarget.value); }} />
      <div className="flex gap-2 md:col-span-2">
        <Button type="submit" loading={save.isPending} disabled={!off.ready || !readings.valid}>{t("portal.installed.saveTakeOff")}</Button>
        <Button variant="ghost" onClick={close}>{t("portal.installed.cancel")}</Button>
      </div>
    </form>
  );
}
