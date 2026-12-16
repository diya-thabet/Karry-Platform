import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, Dialog, TextField } from "@karry/ui";
import { useAcceptStop, useStopMechanics, type Stop, type StopItem } from "./stops";
import { plannedInstant } from "./workOrders";

/** A ticked list: which of these are kept. */
function usePicked(initial: readonly string[]) {
  const [picked, setPicked] = useState<readonly string[]>(initial);
  const toggle = (value: string, on: boolean) => { setPicked(on ? [...picked, value] : picked.filter((other) => other !== value)); };
  return { picked, toggle };
}

/** The stop as the planner changes it: day, hours, what is done and by whom. */
function useStopDraft(stop: Stop) {
  const [when, setWhen] = useState({ day: stop.date, start: "08:00", end: "12:00" });
  const items = usePicked(stop.items.map((item) => item.id));
  const people = usePicked([]);
  return { when, setWhen, items, people };
}

type Draft = ReturnType<typeof useStopDraft>;

/** The hours of the stop, when its end is after its start. */
function hoursOf({ day, start, end }: Draft["when"]) {
  const from = plannedInstant(`${day}T${start}`);
  const to = plannedInstant(`${day}T${end}`);
  return from !== null && to !== null && to > from ? { start: from, end: to } : null;
}

/** The request, or null while something is missing. The latest day is the first due date of what is kept. */
function requestOf(stop: Stop, draft: Draft) {
  const items = stop.items.filter((item) => draft.items.picked.includes(item.id));
  const hours = draft.when.day > latestDay(items, stop.date) ? null : hoursOf(draft.when);
  const missing = [draft.people.picked.length, items.length].includes(0);
  if (hours === null || missing) {
    return null;
  }

  return { assetId: stop.assetId, plan: { ...hours, mechanics: [...draft.people.picked] }, items: items.map(({ kind, id }) => ({ kind, id })) };
}

/** An overdue item may be done on the proposed day at the earliest one can. */
function latestDay(items: readonly StopItem[], proposed: string): string {
  const first = items.map((item) => item.dueDate).sort((a, b) => a.localeCompare(b))[0] ?? proposed;
  return first < proposed ? proposed : first;
}

function When({ draft }: { draft: Draft }) {
  const { t } = useTranslation();
  const field = (part: "day" | "start" | "end") => (event: { currentTarget: { value: string } }) => { draft.setWhen({ ...draft.when, [part]: event.currentTarget.value }); };
  return (
    <div className="grid gap-3 md:grid-cols-3">
      <TextField type="date" label={t("portal.stops.day")} value={draft.when.day} onChange={field("day")} />
      <TextField type="time" label={t("portal.workOrders.start")} value={draft.when.start} onChange={field("start")} />
      <TextField type="time" label={t("portal.workOrders.end")} value={draft.when.end} onChange={field("end")} />
    </div>
  );
}

function Choices({ legend, options, list }: { legend: string; options: { value: string; label: string }[]; list: Draft["items"] }) {
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="font-medium">{legend}</legend>
      {options.map((option) => (
        <Checkbox key={option.value} label={option.label} checked={list.picked.includes(option.value)} onChange={(event) => { list.toggle(option.value, event.currentTarget.checked); }} />
      ))}
    </fieldset>
  );
}

/** US-P4-MNT-14 AC3: the planner accepts the stop, or changes it first. */
export function AcceptStopDialog({ stop, siteId, close }: { stop: Stop; siteId: string; close: () => void }) {
  const { t } = useTranslation();
  const mechanics = useStopMechanics({ siteId });
  const draft = useStopDraft(stop);
  const accept = useAcceptStop(close);
  const request = requestOf(stop, draft);
  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { close(); } }}
      title={t("portal.stops.accept", { machine: stop.assetCode })}
      description={t("portal.stops.acceptHint")}
      closeLabel={t("portal.workOrders.cancelDialog")}
      footer={(
        <>
          <Button variant="secondary" onClick={close}>{t("portal.workOrders.cancelDialog")}</Button>
          <Button loading={accept.isPending} disabled={request === null} onClick={() => { if (request) { accept.mutate(request); } }}>{t("portal.stops.confirm")}</Button>
        </>
      )}
    >
      <div className="flex flex-col gap-4">
        <When draft={draft} />
        <Choices legend={t("portal.stops.items")} options={stop.items.map((item) => ({ value: item.id, label: item.name }))} list={draft.items} />
        <Choices legend={t("portal.workOrders.mechanics")} options={(mechanics.data ?? []).map((person) => ({ value: person.subject, label: person.name }))} list={draft.people} />
      </div>
    </Dialog>
  );
}
