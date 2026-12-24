import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextAreaField } from "@karry/ui";

export interface CloseTexts { open: string; reason: string; hint: string; confirm: string }

/** Closes what was signed on a tablet without posting it: a reason is asked first. */
export function CloseForm({ texts, busy, onClose }: { texts: CloseTexts; busy: boolean; onClose: (reason: string) => void }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState<string | null>(null);
  if (reason === null) {
    return <div><Button type="button" variant="secondary" onClick={() => { setReason(""); }}>{texts.open}</Button></div>;
  }

  return (
    <form className="flex flex-col gap-3" noValidate aria-label={texts.open} onSubmit={(event) => { event.preventDefault(); onClose(reason.trim()); }}>
      <TextAreaField label={texts.reason} description={texts.hint} value={reason} required onChange={(event) => { setReason(event.target.value); }} />
      <div className="flex flex-wrap gap-3">
        <Button type="submit" disabled={busy || reason.trim() === ""}>{texts.confirm}</Button>
        <Button type="button" variant="secondary" onClick={() => { setReason(null); }}>{t("portal.issues.cancel")}</Button>
      </div>
    </form>
  );
}
