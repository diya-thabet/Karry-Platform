import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import { localInstant } from "../assets/api";
import { useEndDowntime, type Downtime } from "./downtime";

/** Only what a person recorded is ended by a person: a work order ends its own stop, a shift stop has an end. */
const endable = (row: Downtime) => row.source === "manual" && row.endedAt == null;

/** When the machine ran again: the moment, or that it is still down, with a way to say when it no longer is. */
export function StopEnd({ row, manage, moment }: { row: Downtime; manage: boolean; moment: Intl.DateTimeFormat }) {
  const { t } = useTranslation();
  const [ending, setEnding] = useState(false);
  if (row.endedAt != null) {
    return <span>{moment.format(new Date(row.endedAt))}</span>;
  }

  return (
    <div className="flex flex-col items-start gap-2">
      <span>{t("portal.downtime.open")}</span>
      {manage && endable(row) && !ending && <Button variant="secondary" onClick={() => { setEnding(true); }}>{t("portal.downtime.end")}</Button>}
      {ending && <EndForm row={row} close={() => { setEnding(false); }} />}
    </div>
  );
}

function EndForm({ row, close }: { row: Downtime; close: () => void }) {
  const { t } = useTranslation();
  const [end, setEnd] = useState("");
  const save = useEndDowntime(row, close);
  const endedAt = localInstant(end);
  const ready = endedAt !== null && new Date(endedAt) > new Date(row.startedAt);
  return (
    <form noValidate aria-label={t("portal.downtime.end")} className="flex flex-col gap-2" onSubmit={(event) => {
      event.preventDefault();
      if (ready) {
        save.mutate(endedAt);
      }
    }}>
      <TextField type="datetime-local" label={t("portal.downtime.ranAgain")} value={end} onChange={(event) => { setEnd(event.currentTarget.value); }} />
      <div className="flex gap-2">
        <Button type="submit" loading={save.isPending} disabled={!ready}>{t("portal.downtime.end")}</Button>
        <Button variant="ghost" onClick={close}>{t("portal.installed.cancel")}</Button>
      </div>
    </form>
  );
}
