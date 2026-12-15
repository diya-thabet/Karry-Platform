import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Checkbox, SelectField } from "@karry/ui";
import { useApi } from "../app/api";
import { useParts } from "./api";
import { useFittedParts } from "./installed";
import { useRequestWork, workOrderPriorities, workOrderTypes, type RequestWorkInput, type WorkOrder } from "./workOrders";

const none = "none";

const empty = { assetId: "", type: "corrective", priority: "normal", description: "", downtime: false, tasks: "", replaces: "", fits: "" };

type Draft = typeof empty;

/** The work as typed: one task a line, a replacement naming the part to take off and the one to put on. */
function bodyOf(draft: Draft): RequestWorkInput {
  const replacing = draft.type === "replacement";
  return {
    assetId: draft.assetId,
    type: draft.type,
    priority: draft.priority,
    description: draft.description.trim(),
    downtimeRequired: draft.downtime,
    tasks: draft.tasks.split("\n").map((line) => line.trim()).filter((line) => line !== ""),
    replacesInstallationId: replacing && draft.replaces !== "" ? draft.replaces : null,
    componentTypeId: replacing && draft.fits !== "" ? draft.fits : null,
  };
}

function useMachines() {
  const api = useApi();
  return useQuery({
    queryKey: ["maintenance", "work-orders", "machines"],
    queryFn: async () => (await api.GET("/api/v1/assets", { params: { query: { limit: 200 } } })).data?.items ?? [],
  });
}

/** Asks for work on a machine (US-P4-MNT-08 AC2). */
export function NewWorkOrderForm({ done }: { done: (order: WorkOrder) => void }) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<Draft>(empty);
  const set = <K extends keyof Draft>(key: K, value: Draft[K]) => { setDraft((current) => ({ ...current, [key]: value })); };
  const machines = useMachines();
  const request = useRequestWork(done);
  const ready = draft.assetId !== "" && draft.description.trim() !== "" && (draft.type !== "replacement" || draft.replaces !== "");

  return (
    <form noValidate aria-label={t("portal.workOrders.new")} className="grid items-end gap-4 md:grid-cols-2" onSubmit={(event) => {
      event.preventDefault();
      if (ready) {
        request.mutate(bodyOf(draft));
      }
    }}>
      <SelectField label={t("portal.workOrders.machine")} value={draft.assetId} onValueChange={(value) => { set("assetId", value); set("replaces", ""); }}
        options={(machines.data ?? []).map((asset) => ({ value: asset.id, label: `${asset.code} ${asset.name}`.trim() }))} />
      <SelectField label={t("portal.workOrders.type")} value={draft.type} onValueChange={(value) => { set("type", value); }}
        options={workOrderTypes.map((value) => ({ value, label: t(`portal.workOrders.type.${value}`) }))} />
      <SelectField label={t("portal.workOrders.priority")} value={draft.priority} onValueChange={(value) => { set("priority", value); }}
        options={workOrderPriorities.map((value) => ({ value, label: t(`portal.workOrders.priority.${value}`) }))} />
      <Checkbox label={t("portal.workOrders.downtime")} checked={draft.downtime} onChange={(event) => { set("downtime", event.currentTarget.checked); }} />
      <label className="flex flex-col gap-2 font-medium md:col-span-2">
        {t("portal.workOrders.what")}
        <textarea value={draft.description} rows={3} maxLength={1000} onChange={(event) => { set("description", event.target.value); }}
          className="rounded-lg border-[length:var(--karry-border-width)] border-divider bg-surface p-3 font-normal" />
      </label>
      <label className="flex flex-col gap-2 font-medium md:col-span-2">
        {t("portal.workOrders.tasks")}
        <span className="text-sm font-normal text-text-muted">{t("portal.workOrders.tasksHelp")}</span>
        <textarea value={draft.tasks} rows={4} onChange={(event) => { set("tasks", event.target.value); }}
          className="rounded-lg border-[length:var(--karry-border-width)] border-divider bg-surface p-3 font-normal" />
      </label>
      {draft.type === "replacement" && <ReplacementFields draft={draft} set={set} />}
      <div className="flex gap-2 md:col-span-2">
        <Button type="submit" loading={request.isPending} disabled={!ready}>{t("portal.workOrders.ask")}</Button>
      </div>
    </form>
  );
}

/** The fitted part to take off, and the catalogue part to put on in its place. */
function ReplacementFields({ draft, set }: { draft: Draft; set: <K extends keyof Draft>(key: K, value: Draft[K]) => void }) {
  const { t } = useTranslation();
  const fitted = useFittedParts({ id: draft.assetId });
  const parts = useParts();
  const onMachine = (fitted.data?.items ?? []).filter((item) => item.removal === null || item.removal === undefined);

  return (
    <>
      <SelectField label={t("portal.workOrders.replaces")} value={draft.replaces} onValueChange={(value) => { set("replaces", value); }}
        options={onMachine.map((item) => ({ value: item.id, label: `${item.part.partName} (${item.part.position})` }))} />
      <SelectField label={t("portal.workOrders.fits")} value={draft.fits || none} onValueChange={(value) => { set("fits", value === none ? "" : value); }}
        options={[{ value: none, label: t("portal.workOrders.sameType") }, ...(parts.data ?? []).map((part) => ({ value: part.id, label: part.sheet.name }))]} />
    </>
  );
}
