import { useMutation, useQuery } from "@tanstack/react-query";
import { useState, type SyntheticEvent } from "react";
import { useAuth } from "@karry/auth";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Card, DataTable, Dialog, EmptyState, SelectField, StatusChip, TextAreaField, TextField } from "@karry/ui";
import { useApi } from "../app/api";
import { tenantSupportKey, useSupportVisit, type SupportSession } from "./supportVisit";

/** The break-glass reason the API accepts (ADR-0029 §4): written, 30 to 500 characters. */
export const reasonMin = 30;
export const reasonMax = 500;

/**
 * Support access to one company (US-P1-OPS-03 AC3, ADR-0029 §4): open a session with the code the company read out,
 * or emergency access with a written reason (the company's administrators are e-mailed, and an alert pages the
 * on-call); the company's sessions, and Continue on the operator's own running one.
 */
export function SupportCard({ tenantId, tenantName }: { tenantId: string; tenantName: string }) {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const { user } = useAuth();
  const { start } = useSupportVisit();
  const [opening, setOpening] = useState(false);
  const sessions = useQuery({
    queryKey: tenantSupportKey(tenantId),
    queryFn: async () => (await api.GET("/api/v1/identity/tenants/{tenantId}/support-sessions", { params: { path: { tenantId } } })).data?.items ?? [],
  });
  const dateTime = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(value));
  const visit = (session: SupportSession) => { start({ tenantId, tenantName, sessionId: session.id, endsAt: session.endsAt }); };

  return (
    <Card
      title={t("portal.operator.support.title")}
      description={t("portal.operator.support.description")}
      actions={<Button onClick={() => { setOpening(true); }}>{t("portal.operator.support.open")}</Button>}
    >
      <DataTable<SupportSession>
        caption={t("portal.support.sessions")}
        rows={sessions.data ?? []}
        rowKey={(s) => s.id}
        loading={sessions.isPending}
        empty={<EmptyState title={t("portal.support.none")} />}
        columns={[
          { key: "started", header: t("portal.support.started"), cell: (s) => <time dateTime={s.startedAt}>{dateTime(s.startedAt)}</time> },
          { key: "who", header: t("portal.support.who"), cell: (s) => <span translate="no">{s.operatorName ?? "—"}</span> },
          {
            key: "mode",
            header: t("portal.support.mode"),
            cell: (s) => <SessionMode session={s} />,
          },
          { key: "status", header: t("portal.support.status"), cell: (s) => <StatusChip status={s.active ? "error" : "pending"}>{t(s.active ? "portal.support.active" : "portal.support.over")}</StatusChip> },
          {
            key: "actions",
            header: t("portal.support.actions"),
            // Only the operator's own session can be continued (the API refuses anyone else's).
            cell: (s) => s.active && s.operatorName === user?.name && (
              <Button variant="secondary" aria-label={t("portal.operator.support.continueNamed", { time: dateTime(s.startedAt) })} onClick={() => { visit(s); }}>
                {t("portal.operator.support.continue")}
              </Button>
            ),
          },
        ]}
      />
      {opening && <OpenDialog tenantId={tenantId} onOpened={visit} onClose={() => { setOpening(false); }} />}
    </Card>
  );
}

function SessionMode({ session }: { session: SupportSession }) {
  const { t } = useTranslation();
  return (
    <span className="flex flex-col gap-1">
      <StatusChip status={session.mode === "break_glass" ? "warning" : "ok"}>{t(`portal.support.mode.${session.mode}`, { defaultValue: session.mode })}</StatusChip>
      {session.reason && <span className="text-sm text-text-muted" translate="no">{session.reason}</span>}
    </span>
  );
}

type Mode = "consent" | "break_glass";

/** Whether the code, or the written reason, can be sent (the reason: 30 to 500 characters, ADR-0029 §4). */
function isFilled(mode: Mode, code: string, reason: string) {
  return mode === "consent" ? code !== "" : reason.length >= reasonMin && reason.length <= reasonMax;
}

/** Opens a session on the company, with its code or a written reason. */
function useOpenSession(tenantId: string, onOpened: (session: SupportSession) => void) {
  const api = useApi();
  return useMutation({
    mutationFn: async (body: { code: string | null; reason: string | null }) => (await api.POST("/api/v1/identity/tenants/{tenantId}/support-sessions", {
      params: { path: { tenantId } },
      body,
    })).data,
    onSuccess: (session) => {
      if (session) {
        onOpened(session);
      }
    },
  });
}

/** With the company's code, or emergency access with a reason; the visit starts as soon as the API opens the session. */
function OpenDialog({ tenantId, onOpened, onClose }: { tenantId: string; onOpened: (session: SupportSession) => void; onClose: () => void }) {
  const { t } = useTranslation();
  const [mode, setMode] = useState<Mode>("consent");
  const [code, setCode] = useState("");
  const [reason, setReason] = useState("");
  const [checked, setChecked] = useState(false);
  const trimmed = reason.trim();
  const emergency = mode === "break_glass";
  const filled = isFilled(mode, code.trim(), trimmed);
  const invalid = checked && !filled;
  const open = useOpenSession(tenantId, onOpened);
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    setChecked(true);
    if (filled) {
      open.mutate(mode === "consent" ? { code: code.trim().toUpperCase(), reason: null } : { code: null, reason: trimmed });
    }
  };

  return (
    <Dialog
      open
      onOpenChange={(next) => { if (!next) { onClose(); } }}
      title={t("portal.operator.support.open")}
      description={t("portal.operator.support.openHint")}
      closeLabel={t("common.close")}
      footer={(
        <>
          <Button variant="secondary" onClick={onClose}>{t("common.cancel")}</Button>
          <Button onClick={submit} variant={emergency ? "danger" : "primary"} loading={open.isPending}>
            {t(emergency ? "portal.operator.support.openEmergency" : "portal.operator.support.open")}
          </Button>
        </>
      )}
    >
      <form noValidate onSubmit={submit} className="flex flex-col gap-4">
        <SelectField
          label={t("portal.operator.support.how")}
          value={mode}
          onValueChange={(value) => { setMode(value === "break_glass" ? "break_glass" : "consent"); setChecked(false); }}
          options={[
            { value: "consent", label: t("portal.operator.support.withCode") },
            { value: "break_glass", label: t("portal.support.mode.break_glass") },
          ]}
        />
        {emergency
          ? <ReasonField value={reason} onChange={setReason} invalid={invalid} />
          : <CodeField value={code} onChange={setCode} invalid={invalid} />}
      </form>
    </Dialog>
  );
}

interface AccessFieldProps { value: string; onChange: (value: string) => void; invalid: boolean }

function CodeField({ value, onChange, invalid }: AccessFieldProps) {
  const { t } = useTranslation();
  return (
    <TextField
      label={t("portal.support.code")}
      description={t("portal.operator.support.codeHint")}
      value={value}
      onChange={(event) => { onChange(event.target.value); }}
      autoComplete="off"
      spellCheck={false}
      className="font-mono uppercase tracking-wider"
      error={invalid ? t("portal.operator.support.codeRequired") : undefined}
      required
    />
  );
}

function ReasonField({ value, onChange, invalid }: AccessFieldProps) {
  const { t } = useTranslation();
  return (
    <>
      <p role="note" className="rounded-lg border-[length:var(--karry-border-width)] border-warning bg-warning-soft p-3 text-sm">{t("portal.operator.support.emergencyWarning")}</p>
      <TextAreaField
        label={t("portal.operator.support.reason")}
        description={t("portal.operator.support.reasonHint", { min: reasonMin, count: value.trim().length })}
        value={value}
        onChange={(event) => { onChange(event.target.value); }}
        maxLength={reasonMax}
        error={invalid ? t("portal.operator.support.reasonLength", { min: reasonMin, max: reasonMax }) : undefined}
        required
      />
    </>
  );
}
