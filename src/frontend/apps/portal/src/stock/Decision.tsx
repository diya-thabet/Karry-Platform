import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextAreaField } from "@karry/ui";

export interface DecisionProps {
  busy: boolean;
  onApprove: () => void;
  onReject: (reason: string) => void;
}

/** Approves what another person submitted, or rejects it with a reason. */
export function Decision({ busy, onApprove, onReject }: DecisionProps) {
  const { t } = useTranslation();
  const [reason, setReason] = useState("");
  return (
    <div className="flex flex-col gap-3">
      <TextAreaField label={t("portal.openings.rejectReason")} value={reason} onChange={(e) => { setReason(e.target.value); }} />
      <div className="flex flex-wrap gap-3">
        <Button type="button" disabled={busy} onClick={onApprove}>{t("portal.openings.approve")}</Button>
        <Button type="button" variant="secondary" disabled={busy} onClick={() => { onReject(reason); }}>{t("portal.openings.reject")}</Button>
      </div>
    </div>
  );
}
