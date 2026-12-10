import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useAuth } from "@karry/auth";
import { useTranslation } from "@karry/i18n";
import { Button, ErrorState, PageHeader, PageSkeleton, SelectField, TextAreaField } from "@karry/ui";
import { useAccess, useApi, useWithStepUp } from "../app/api";
import { Trail } from "../shell/Trail";
import { flagExplanation, FlagsSettlePermission, type IntegrityFlag } from "./api";
import { caseResolutions, CasesManagePermission, useCaseChange, useCaseFile, type CaseFile } from "./casesApi";
import { CaseState } from "./CasesPage";

/** One case (US-P3-INT-01 AC3): its flags and their evidence, who handles it, what was written, and how it ended. */
export function CasePage({ caseId }: { caseId: string }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const file = useCaseFile(caseId);

  if (file.isError) {
    return <ErrorState onRetry={() => void file.refetch()} />;
  }

  if (!file.data) {
    return <PageSkeleton />;
  }

  const found = file.data;
  const open = !found.case.resolvedAt;
  return (
    <div className="flex max-w-3xl flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/assets/integrity", label: t("portal.integrity.flags.title") }, { to: "/assets/integrity/cases", label: t("portal.integrity.case.list") }]} />}
        title={found.case.title}
        titleTranslate="no"
        status={<CaseState found={found.case} />}
      />
      {found.case.resolutionComment && <p translate="no">{found.case.resolutionComment}</p>}
      <Flags flags={found.flags} />
      {open && can(CasesManagePermission) && <Assignee file={found} />}
      <Comments file={found} />
      {open && can(FlagsSettlePermission) && <Resolve file={found} />}
    </div>
  );
}

function Flags({ flags }: { flags: IntegrityFlag[] }) {
  const { t } = useTranslation();
  return (
    <section aria-labelledby="case-flags" className="flex flex-col gap-3">
      <h2 id="case-flags" className="text-base font-semibold">{t("portal.integrity.flags.title")}</h2>
      <ul className="flex flex-col gap-3">
        {flags.map((flag) => (
          <li key={flag.id} className="flex flex-col gap-1 rounded-lg border-[length:var(--karry-border-width)] border-divider p-4">
            <span className="font-semibold">{t(`portal.integrity.rule.${flag.rule}.title`, { defaultValue: flag.rule })}</span>
            <span>{flagExplanation(t, flag)}</span>
            {flag.details.storageId && (
              <Link to="/settings/fuel-storages/$storageId" params={{ storageId: flag.details.storageId }} className="text-primary underline underline-offset-4">
                {t("portal.fuel.openStorage")}
              </Link>
            )}
            {flag.evidence.length > 0 && <span className="text-sm text-text-muted">{t("portal.integrity.flags.evidence", { count: flag.evidence.length })}</span>}
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Takes the case, or gives it back: the person signed in is the only one the portal can name here. */
function Assignee({ file }: { file: CaseFile }) {
  const { t } = useTranslation();
  const api = useApi();
  const { user } = useAuth();
  const mine = file.case.assignee === user?.subject;
  const assign = useCaseChange<string | null>(file.case.id, async (assignee) => (await api.PUT("/api/v1/integrity/cases/{caseId}/assignee", {
    params: { path: { caseId: file.case.id } }, headers: { "If-Match": file.case.version }, body: { assignee },
  })).data, t("portal.integrity.case.saved"));

  return (
    <div className="flex flex-wrap items-center gap-3">
      <span>{t(mine ? "portal.integrity.case.mine" : file.case.assignee ? "portal.integrity.case.assigned" : "portal.integrity.case.unassigned")}</span>
      <Button variant="secondary" loading={assign.isPending} onClick={() => { assign.mutate(mine ? null : (user?.subject ?? null)); }}>
        {t(mine ? "portal.integrity.case.release" : "portal.integrity.case.take")}
      </Button>
    </div>
  );
}

function Comments({ file }: { file: CaseFile }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  return (
    <section aria-labelledby="case-comments" className="flex flex-col gap-3">
      <h2 id="case-comments" className="text-base font-semibold">{t("portal.integrity.case.comments")}</h2>
      {file.comments.length === 0 && <p className="text-text-muted">{t("portal.integrity.case.comments.none")}</p>}
      <ul className="flex flex-col gap-2">
        {file.comments.map((comment) => (
          <li key={comment.id} className="flex flex-col">
            <span className="text-sm text-text-muted">{t("portal.integrity.case.date", { at: new Date(comment.at) })}</span>
            <span translate="no">{comment.text}</span>
          </li>
        ))}
      </ul>
      {!file.case.resolvedAt && can(CasesManagePermission) && <NewComment file={file} />}
    </section>
  );
}

function NewComment({ file }: { file: CaseFile }) {
  const { t } = useTranslation();
  const api = useApi();
  const [text, setText] = useState("");
  const add = useCaseChange<string>(file.case.id, async (said) => {
    const answered = (await api.POST("/api/v1/integrity/cases/{caseId}/comments", { params: { path: { caseId: file.case.id } }, body: { text: said } })).data;
    setText("");
    return answered;
  }, t("portal.integrity.case.saved"));
  const said = text.trim();

  return (
    <form className="flex flex-col items-start gap-2" aria-label={t("portal.integrity.case.comment")} onSubmit={(event) => { event.preventDefault(); if (said) { add.mutate(said); } }}>
      <TextAreaField label={t("portal.integrity.case.comment")} value={text} maxLength={1000} onChange={(event) => { setText(event.currentTarget.value); }} />
      <Button type="submit" loading={add.isPending} disabled={!said}>{t("portal.integrity.case.comment.add")}</Button>
    </form>
  );
}

/** Ending a case closes its open flags; it asks for a recent sign-in. */
function Resolve({ file }: { file: CaseFile }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const [resolution, setResolution] = useState<string>("explained");
  const [comment, setComment] = useState("");
  const resolve = useCaseChange<string>(file.case.id, (said) => withStepUp(async () => (await api.POST("/api/v1/integrity/cases/{caseId}/resolve", {
    params: { path: { caseId: file.case.id } }, headers: { "If-Match": file.case.version }, body: { resolution, comment: said },
  })).data), t("portal.integrity.case.saved"));
  const said = comment.trim();

  return (
    <section aria-labelledby="case-resolve" className="flex flex-col items-start gap-3">
      <h2 id="case-resolve" className="text-base font-semibold">{t("portal.integrity.case.resolve")}</h2>
      <SelectField label={t("portal.integrity.case.resolution")} value={resolution} onValueChange={setResolution}
        options={caseResolutions.map((value) => ({ value, label: t(`portal.integrity.case.resolution.${value}`) }))} />
      <TextAreaField label={t("portal.integrity.case.conclusion")} value={comment} maxLength={1000} onChange={(event) => { setComment(event.currentTarget.value); }} />
      <Button loading={resolve.isPending} disabled={!said} onClick={() => { resolve.mutate(said); }}>{t("portal.integrity.case.resolve.action")}</Button>
    </section>
  );
}
