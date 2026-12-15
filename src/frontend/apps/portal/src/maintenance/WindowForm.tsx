import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField } from "@karry/ui";
import { useAccess } from "../app/api";
import { SettingsManagePermission, useSaveWindow, useWindow } from "./plans";

const whole = (text: string, max: number): number | null => /^\d{1,3}$/.test(text.trim()) && Number(text) <= max ? Number(text) : null;

/** When a task counts as due soon: days before its date, and a share of its interval before its use (US-P4-MNT-07 AC2). */
export function WindowForm() {
  const { t } = useTranslation();
  const { can } = useAccess();
  const window = useWindow();
  if (!window.data) {
    return null;
  }

  return can(SettingsManagePermission)
    ? <Editable key={`${String(window.data.days)}/${String(window.data.sharePercent)}`} days={window.data.days} share={window.data.sharePercent} />
    : <p className="text-sm text-text-muted">{t("portal.plans.windowIs", { days: window.data.days, share: window.data.sharePercent })}</p>;
}

function Editable({ days, share }: { days: number | string; share: number | string }) {
  const { t } = useTranslation();
  const save = useSaveWindow();
  const [draft, setDraft] = useState({ days: String(days), share: String(share) });
  const [rightDays, rightShare] = [whole(draft.days, 365), whole(draft.share, 100)];

  return (
    <form noValidate aria-label={t("portal.plans.window")} className="flex flex-wrap items-end gap-3" onSubmit={(event) => {
      event.preventDefault();
      if (rightDays !== null && rightShare !== null) {
        save.mutate({ days: rightDays, sharePercent: rightShare });
      }
    }}>
      <TextField label={t("portal.plans.windowDays")} inputMode="numeric" value={draft.days} error={rightDays === null ? t("portal.plans.windowInvalid") : undefined}
        onChange={(event) => { const value = event.currentTarget.value; setDraft((d) => ({ ...d, days: value })); }} />
      <TextField label={t("portal.plans.windowShare")} inputMode="numeric" value={draft.share} error={rightShare === null ? t("portal.plans.windowInvalid") : undefined}
        onChange={(event) => { const value = event.currentTarget.value; setDraft((d) => ({ ...d, share: value })); }} />
      <Button type="submit" loading={save.isPending} disabled={rightDays === null || rightShare === null}>{t("portal.plans.saveWindow")}</Button>
    </form>
  );
}
