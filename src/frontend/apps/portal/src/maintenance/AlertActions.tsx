import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, Dialog, TextField } from "@karry/ui";
import { useAlertAction, useInStock, actionsOf, type Alert, type AlertAction } from "./alerts";

/** The steps that need a word: the order's reference, or why the alert is dismissed. */
type Worded = "order" | "dismiss";

const isWorded = (action: AlertAction): action is Worded => action === "order" || action === "dismiss";

/** What can be done with an alert from here (US-P4-MNT-12 AC3), and whether the part is on the shelf already. */
export function AlertActions({ alert }: { alert: Alert }) {
  const { t } = useTranslation();
  const act = useAlertAction(alert);
  const stock = useInStock(alert);
  const [asking, setAsking] = useState<Worded | null>(null);
  const actions = actionsOf(alert);
  const named = { part: alert.figures.partName, machine: alert.figures.assetCode };

  if (actions.length === 0) {
    return null;
  }

  return (
    <div className="flex flex-col items-start gap-2">
      <div className="flex flex-wrap gap-2">
        {actions.map((action) => (
          <Button key={action} variant={action === "dismiss" ? "ghost" : "secondary"} aria-label={t(`portal.alerts.do.${action}.named`, named)}
            onClick={() => { if (isWorded(action)) { setAsking(action); } else { act.mutate({ action, reference: null, reason: null }); } }}>
            {t(`portal.alerts.do.${action}`)}
          </Button>
        ))}
      </div>
      <Checkbox label={t("portal.alerts.inStock")} checked={alert.inStock} onChange={(event) => { stock.mutate(event.currentTarget.checked); }} />
      {asking && <StepDialog alert={alert} action={asking} close={() => { setAsking(null); }} />}
    </div>
  );
}

function StepDialog({ alert, action, close }: { alert: Alert; action: Worded; close: () => void }) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const [checked, setChecked] = useState(false);
  const act = useAlertAction(alert, close);
  const word = text.trim();
  const confirm = () => {
    setChecked(true);
    if (word !== "") {
      act.mutate({ action, reference: action === "order" ? word : null, reason: action === "dismiss" ? word : null });
    }
  };

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { close(); } }}
      title={t(`portal.alerts.do.${action}.named`, { part: alert.figures.partName, machine: alert.figures.assetCode })}
      description={t(`portal.alerts.${action}Hint`)}
      closeLabel={t("portal.alerts.cancel")}
      footer={(
        <>
          <Button variant="secondary" onClick={close}>{t("portal.alerts.cancel")}</Button>
          <Button loading={act.isPending} onClick={confirm}>{t(`portal.alerts.do.${action}`)}</Button>
        </>
      )}
    >
      <TextField label={t(`portal.alerts.${action}Text`)} maxLength={200} value={text} error={checked && word === "" ? t("portal.alerts.textRequired") : undefined}
        onChange={(event) => { setText(event.currentTarget.value); }} />
    </Dialog>
  );
}
