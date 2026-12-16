import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, Dialog, TextField } from "@karry/ui";
import { ReplacementDialog } from "./ReplacementDialog";
import { plannedInstant, useSteps, useMechanics, useWorkAction, type WorkAction, type WorkOrder } from "./workOrders";

/** The steps the caller may take on a work order; those that need a word or a plan ask for it first (US-P4-MNT-08 AC1). */
export function WorkOrderActions({ order }: { order: WorkOrder }) {
  const { t } = useTranslation();
  const steps = useSteps(order);
  const act = useWorkAction(order);
  const [asking, setAsking] = useState<{ action: WorkAction; ask: "reason" | "plan" | "replacement" } | null>(null);

  if (steps.length === 0) {
    return null;
  }

  return (
    <div className="flex flex-wrap gap-2">
      {steps.map((step) => (
        <Button key={step.action} variant={step.action === "cancel" ? "ghost" : "secondary"} loading={act.isPending && act.variables.action === step.action}
          onClick={() => { if (step.ask) { setAsking({ action: step.action, ask: step.ask }); } else { act.mutate({ action: step.action, reason: null, plan: null }); } }}>
          {t(`portal.workOrders.do.${step.action}`)}
        </Button>
      ))}
      {asking && <AskDialog order={order} asking={asking} close={() => { setAsking(null); }} />}
    </div>
  );
}

/** The question a step asks before it is taken. */
function AskDialog({ order, asking, close }: { order: WorkOrder; asking: { action: WorkAction; ask: "reason" | "plan" | "replacement" }; close: () => void }) {
  switch (asking.ask) {
    case "reason": return <ReasonDialog order={order} action={asking.action} close={close} />;
    case "plan": return <PlanDialog order={order} close={close} />;
    case "replacement": return <ReplacementDialog order={order} close={close} />;
  }
}

function ReasonDialog({ order, action, close }: { order: WorkOrder; action: WorkAction; close: () => void }) {
  const { t } = useTranslation();
  const [text, setText] = useState("");
  const [checked, setChecked] = useState(false);
  const act = useWorkAction(order, close);
  const reason = text.trim();

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { close(); } }}
      title={t(`portal.workOrders.do.${action}`)}
      description={t(`portal.workOrders.${action}Hint`)}
      closeLabel={t("portal.workOrders.cancelDialog")}
      footer={(
        <>
          <Button variant="secondary" onClick={close}>{t("portal.workOrders.cancelDialog")}</Button>
          <Button loading={act.isPending} onClick={() => { setChecked(true); if (reason !== "") { act.mutate({ action, reason, plan: null }); } }}>{t(`portal.workOrders.do.${action}`)}</Button>
        </>
      )}
    >
      <TextField label={t("portal.workOrders.reason")} maxLength={1000} value={text} error={checked && reason === "" ? t("portal.workOrders.textRequired") : undefined}
        onChange={(event) => { setText(event.currentTarget.value); }} />
    </Dialog>
  );
}

/** Plans the work: when it starts and ends, and which mechanics do it. */
function PlanDialog({ order, close }: { order: WorkOrder; close: () => void }) {
  const { t } = useTranslation();
  const mechanics = useMechanics(order.id);
  const [times, setTimes] = useState({ start: "", end: "" });
  const [picked, setChosen] = useState<readonly string[]>(order.plan?.mechanics ?? []);
  const offered = mechanics.data?.candidates ?? [];
  const chosen = picked.filter((subject) => offered.some((person) => person.subject === subject));
  const act = useWorkAction(order, close);
  const start = plannedInstant(times.start);
  const end = plannedInstant(times.end);
  const ready = start !== null && end !== null && end > start && chosen.length > 0 && chosen.length <= 10;
  const toggle = (subject: string, on: boolean) => { setChosen(on ? [...chosen, subject] : chosen.filter((other) => other !== subject)); };

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { close(); } }}
      title={t("portal.workOrders.do.schedule")}
      description={t("portal.workOrders.scheduleHint")}
      closeLabel={t("portal.workOrders.cancelDialog")}
      footer={(
        <>
          <Button variant="secondary" onClick={close}>{t("portal.workOrders.cancelDialog")}</Button>
          <Button loading={act.isPending} disabled={!ready} onClick={() => { act.mutate({ action: "schedule", reason: null, plan: { start, end, mechanics: [...chosen] } }); }}>
            {t("portal.workOrders.do.schedule")}
          </Button>
        </>
      )}
    >
      <div className="flex flex-col gap-4">
        <TextField type="datetime-local" label={t("portal.workOrders.start")} value={times.start} onChange={(event) => { setTimes({ ...times, start: event.currentTarget.value }); }} />
        <TextField type="datetime-local" label={t("portal.workOrders.end")} value={times.end} onChange={(event) => { setTimes({ ...times, end: event.currentTarget.value }); }} />
        <fieldset className="flex flex-col gap-2">
          <legend className="font-medium">{t("portal.workOrders.mechanics")}</legend>
          {offered.map((person) => (
            <Checkbox key={person.subject} label={person.name} checked={chosen.includes(person.subject)} onChange={(event) => { toggle(person.subject, event.currentTarget.checked); }} />
          ))}
        </fieldset>
      </div>
    </Dialog>
  );
}
