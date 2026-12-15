import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Dialog, TextField } from "@karry/ui";
import { useSetBaseline, type DueItem } from "./plans";

/** The planner says the day a task was last done on a machine, before the platform knew (decision 6 of the P4.6 plan). */
export function BaselineDialog({ item, close }: { item: DueItem; close: () => void }) {
  const { t } = useTranslation();
  const [day, setDay] = useState(item.since ?? "");
  const save = useSetBaseline(item, close);
  const today = new Date().toISOString().slice(0, 10);

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { close(); } }}
      title={t("portal.plans.lastDone")}
      description={t("portal.plans.lastDoneHint", { task: item.taskName, machine: item.assetCode })}
      closeLabel={t("portal.plans.cancel")}
      footer={(
        <>
          <Button variant="secondary" onClick={close}>{t("portal.plans.cancel")}</Button>
          <Button loading={save.isPending} disabled={day === "" || day > today} onClick={() => { save.mutate(day); }}>{t("portal.plans.save")}</Button>
        </>
      )}
    >
      <TextField type="date" label={t("portal.plans.lastDoneOn")} value={day} max={today} onChange={(event) => { setDay(event.currentTarget.value); }} />
    </Dialog>
  );
}
