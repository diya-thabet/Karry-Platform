import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, EmptyState, StatusChip, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { movementsKey, OtherUseApprovePermission, useOtherUses, type OtherUse, type Storage } from "./api";
import { Flags } from "./Flags";
import { useFuelFormat } from "./format";

/** A decision's note: empty is fine for an approval, but a typed note (and every decline's) is a reason of 10 to 500 characters. */
const minNote = 10;

type Verdict = "approve" | "decline";

/** Approving or declining, asking for a recent sign-in; the list is read again so the decision shows at once. */
function useDecision(storageId: string, use: OtherUse) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  return useMutation({
    mutationFn: async (input: { decision: Verdict; note: string }) => withStepUp(async () => (await api.POST("/api/v1/fuel/other-uses/{otherUseId}/decision", {
      params: { path: { otherUseId: use.id } }, body: { decision: input.decision, note: input.note.trim() === "" ? null : input.note.trim() },
    })).data),
    onSuccess: async (_saved, input) => {
      await queryClient.invalidateQueries({ queryKey: movementsKey(storageId, "other-uses") });
      toast({ status: "ok", title: t(input.decision === "approve" ? "portal.fuel.otherUseApproved" : "portal.fuel.otherUseDeclined") });
    },
  });
}

/** The note and the two buttons of a site manager looking at an undecided use. */
function DecideForm({ storageId, use }: { storageId: string; use: OtherUse }) {
  const { t } = useTranslation();
  const [note, setNote] = useState("");
  const decide = useDecision(storageId, use);
  const typed = note.trim().length;
  const noteOk = typed === 0 || typed >= minNote;
  return (
    <form className="flex min-w-64 flex-col gap-2" noValidate aria-label={t("portal.fuel.decideOn", { who: use.counterparty })} onSubmit={(event) => { event.preventDefault(); }}>
      <TextField label={t("portal.fuel.decisionNote")} description={t("portal.fuel.decisionNoteHelp")} maxLength={500} value={note} onChange={(event) => { setNote(event.currentTarget.value); }} />
      <div className="flex gap-2">
        <Button loading={decide.isPending} disabled={!noteOk} onClick={() => { decide.mutate({ decision: "approve", note }); }}>{t("portal.fuel.approve")}</Button>
        <Button variant="secondary" loading={decide.isPending} disabled={typed < minNote} onClick={() => { decide.mutate({ decision: "decline", note }); }}>{t("portal.fuel.decline")}</Button>
      </div>
    </form>
  );
}

/** Where the use stands: decided (who said what), waiting for a manager who can decide, or just waiting. */
function Standing({ storageId, use, canDecide }: { storageId: string; use: OtherUse; canDecide: boolean }) {
  const { t } = useTranslation();
  const { decision } = use;
  if (decision) {
    const approved = decision.verdict === "approved";
    return (
      <span className="flex flex-col gap-1">
        <StatusChip status={approved ? "ok" : "error"}>{t(approved ? "portal.fuel.approved" : "portal.fuel.declined")}</StatusChip>
        {decision.note && <span>{decision.note}</span>}
      </span>
    );
  }

  return canDecide ? <DecideForm storageId={storageId} use={use} /> : <StatusChip status="pending">{t("portal.fuel.waitingManager")}</StatusChip>;
}

/** The storage's other uses (generator, outside vehicle, sale), and the site manager's decision on each (US-P3-FUEL-05). */
export function OtherUsesCard({ storage }: { storage: Storage }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const uses = useOtherUses(storage.id);
  const format = useFuelFormat();
  const canDecide = can(OtherUseApprovePermission);
  const kind = (value: string) => t(`portal.fuel.otherKind.${value}`, { defaultValue: value });
  return (
    <Card>
      <div className="flex flex-col gap-4">
        <h2 className="text-lg font-semibold">{t("portal.fuel.otherUses")}</h2>
        <DataTable<OtherUse>
          caption={t("portal.fuel.otherUses")} rows={uses.data ?? []} rowKey={(u) => u.id} loading={uses.isPending} empty={<EmptyState title={t("portal.fuel.noOtherUses")} />}
          columns={[
            { key: "at", header: t("portal.fuel.at"), cell: (u) => format.time(u.at) },
            { key: "kind", header: t("portal.fuel.otherKindHeader"), cell: (u) => `${kind(u.kind)} · ${u.counterparty}` },
            { key: "litres", header: t("portal.fuel.litres"), cell: (u) => format.number(u.litres) },
            { key: "reason", header: t("portal.fuel.reason"), cell: (u) => u.reason },
            { key: "standing", header: t("portal.fuel.decision"), cell: (u) => <Standing storageId={storage.id} use={u} canDecide={canDecide} /> },
            { key: "flags", header: t("portal.fuel.flags"), cell: (u) => <Flags flags={u.flags} /> },
          ]}
        />
      </div>
    </Card>
  );
}
