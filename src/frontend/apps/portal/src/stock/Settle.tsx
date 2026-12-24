import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextAreaField, useToast } from "@karry/ui";
import { useAccess } from "../app/api";
import { StockApproveAdjustmentPermission, StockIssuePermission, takesGoods, type Store, type Unposted } from "./api";
import type { Held } from "./HeldFields";
import { SourceFields } from "./SourceFields";
import { useSettling } from "./unposted";
import { correctionsOf, signedSource, type Source } from "./unpostedDraft";

interface SettleProps {
  unposted: Unposted;
  store: Store;
}

/** The two ways to settle a signed issue, each for those who may: post it, or close it with a reason. */
export function Settle({ held, ...props }: SettleProps & { held: Held }) {
  const { can } = useAccess();
  return (
    <>
      {can(StockIssuePermission) && takesGoods(props.store) && <PostSigned {...props} held={held} />}
      {can(StockApproveAdjustmentPermission) && <CloseSigned {...props} />}
    </>
  );
}

/** Posts it as signed, or from where the parts are now known to have come. */
function PostSigned({ unposted, store, held }: SettleProps & { held: Held }) {
  const { t } = useTranslation();
  const toast = useToast();
  const { post } = useSettling(store);
  const [found, setFound] = useState<Record<number, Source>>({});
  const send = () => {
    post.mutate({ signedIssueId: unposted.id, corrections: correctionsOf(unposted.lines, found) }, { onSuccess: () => { toast({ status: "ok", title: t("portal.unposted.posted") }); } });
  };
  return (
    <form className="flex flex-col gap-3" noValidate aria-label={t("portal.unposted.post")} onSubmit={(event) => { event.preventDefault(); send(); }}>
      <p className="text-text-muted">{t("portal.unposted.postHint")}</p>
      {unposted.lines.map((line, at) => {
        const signed = signedSource(line);
        const source = found[at] ?? signed;
        return (
          <SourceFields key={at} index={at + 1} line={line} signed={signed} source={source} bins={held.bins}
            item={held.items.find((item) => item.id === line.itemId)} row={held.stock.find((row) => row.itemId === line.itemId)}
            onChange={(values) => { setFound((all) => ({ ...all, [at]: { ...source, ...values } })); }} />
        );
      })}
      <div><Button type="submit" disabled={post.isPending}>{t("portal.unposted.post")}</Button></div>
    </form>
  );
}

/** Says why it will not be posted: nothing leaves the stock for it. */
function CloseSigned({ unposted, store }: SettleProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const { close } = useSettling(store);
  const [reason, setReason] = useState<string | null>(null);
  if (reason === null) {
    return <div><Button type="button" variant="secondary" onClick={() => { setReason(""); }}>{t("portal.unposted.close")}</Button></div>;
  }

  const send = () => {
    close.mutate({ signedIssueId: unposted.id, reason: reason.trim() }, { onSuccess: () => { toast({ status: "ok", title: t("portal.unposted.closed") }); } });
  };
  return (
    <form className="flex flex-col gap-3" noValidate aria-label={t("portal.unposted.close")} onSubmit={(event) => { event.preventDefault(); send(); }}>
      <TextAreaField label={t("portal.unposted.closeReason")} description={t("portal.unposted.closeHint")} value={reason} required onChange={(event) => { setReason(event.target.value); }} />
      <div className="flex flex-wrap gap-3">
        <Button type="submit" disabled={close.isPending || reason.trim() === ""}>{t("portal.unposted.closeConfirm")}</Button>
        <Button type="button" variant="secondary" onClick={() => { setReason(null); }}>{t("portal.issues.cancel")}</Button>
      </div>
    </form>
  );
}
