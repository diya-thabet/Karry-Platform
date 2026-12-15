import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import { useAccess } from "../app/api";
import { MaintenanceSettingsPermission, useBuffer, useSaveBuffer } from "./alerts";

/** A whole number of days from 0 to 365, or null. */
function daysOf(text: string): number | null {
  const value = text.trim();
  return /^\d{1,3}$/.test(value) && Number(value) <= 365 ? Number(value) : null;
}

/** The margin of days kept before a part is needed (MNT-12 AC1): read by all, changed by those who may. */
export function BufferForm() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const buffer = useBuffer();

  if (buffer === null) {
    return null;
  }

  return can(MaintenanceSettingsPermission)
    ? <BufferInput key={buffer} buffer={buffer} />
    : <p className="text-sm text-text-muted">{t("portal.alerts.bufferIs", { days: String(buffer) })}</p>;
}

function BufferInput({ buffer }: { buffer: number }) {
  const { t } = useTranslation();
  const [text, setText] = useState(String(buffer));
  const save = useSaveBuffer();
  const days = daysOf(text);

  return (
    <form noValidate className="flex flex-wrap items-end gap-2" onSubmit={(event) => {
      event.preventDefault();
      if (days !== null) {
        save.mutate(days);
      }
    }}>
      <TextField label={t("portal.alerts.buffer")} description={t("portal.alerts.bufferHelp")} inputMode="numeric" value={text}
        error={days === null ? t("portal.alerts.bufferInvalid") : undefined} onChange={(event) => { setText(event.currentTarget.value); }} />
      <Button type="submit" variant="secondary" loading={save.isPending} disabled={days === null || days === buffer}>{t("portal.alerts.saveBuffer")}</Button>
    </form>
  );
}
