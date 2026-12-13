import { useState } from "react";
import { useAuth } from "@karry/auth";
import { useTranslation } from "@karry/i18n";
import { Button, SelectField } from "@karry/ui";
import { useApi } from "../app/api";
import { useCaseAssignees, useCaseChange, type CaseFile } from "./casesApi";

/** Who handles the case: take it, give it back, or give it to a colleague who may handle cases at its site. */
export function Assignee({ file }: { file: CaseFile }) {
  const { t } = useTranslation();
  const api = useApi();
  const { user } = useAuth();
  const candidates = useCaseAssignees(file.case.id).data ?? [];
  const assignee = file.case.assignee;
  const mine = assignee === user?.subject;
  const assign = useCaseChange<string | null>(file.case.id, async (subject) => (await api.PUT("/api/v1/integrity/cases/{caseId}/assignee", {
    params: { path: { caseId: file.case.id } }, headers: { "If-Match": file.case.version }, body: { assignee: subject },
  })).data, t("portal.integrity.case.saved"));
  const others = candidates.filter((person) => person.subject !== assignee && person.subject !== user?.subject);

  return (
    <div className="flex flex-col items-start gap-3">
      <div className="flex flex-wrap items-center gap-3">
        <HandledBy mine={mine} assignee={assignee} name={candidates.find((person) => person.subject === assignee)?.name} />
        <Button variant="secondary" loading={assign.isPending} onClick={() => { assign.mutate(mine ? null : (user?.subject ?? null)); }}>
          {t(mine ? "portal.integrity.case.release" : "portal.integrity.case.take")}
        </Button>
      </div>
      {others.length > 0 && <GiveTo people={others} pending={assign.isPending} onGive={assign.mutate} />}
    </div>
  );
}

/** Whose case it is; a colleague's name is known to those who may give cases, others read that it is taken. */
function HandledBy({ mine, assignee, name }: { mine: boolean; assignee: string | null | undefined; name: string | undefined }) {
  const { t } = useTranslation();
  if (mine) {
    return <span>{t("portal.integrity.case.mine")}</span>;
  }

  if (name) {
    return <span>{t("portal.integrity.case.assignedTo", { name })}</span>;
  }

  return <span>{t(assignee ? "portal.integrity.case.assigned" : "portal.integrity.case.unassigned")}</span>;
}

function GiveTo({ people, pending, onGive }: { people: { subject: string; name: string }[]; pending: boolean; onGive: (subject: string) => void }) {
  const { t } = useTranslation();
  const [chosen, setChosen] = useState("");
  const picked = people.some((person) => person.subject === chosen) ? chosen : "";
  return (
    <div className="flex flex-wrap items-end gap-3">
      <SelectField label={t("portal.integrity.case.give")} value={picked} onValueChange={setChosen}
        options={people.map((person) => ({ value: person.subject, label: person.name }))} />
      <Button variant="secondary" loading={pending} disabled={!picked} onClick={() => { onGive(picked); }}>{t("portal.integrity.case.give.action")}</Button>
    </div>
  );
}
