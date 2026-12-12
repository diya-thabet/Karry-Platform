import { useMutation } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, Card, Checkbox, PageHeader, TextAreaField, TextField } from "@karry/ui";
import { useApi } from "../app/api";
import { lastReference } from "../app/lastReference";

const MessageMax = 4000;
/** The build's release, the same name the error reports and the field app use; read when the message is sent. */
const appVersion = () => (import.meta.env.VITE_RELEASE as string | undefined) ?? "dev";

/** The browser and the screen: sent only when the person ticks the box. */
function device(): string {
  return `${navigator.userAgent} | ${String(window.innerWidth)}x${String(window.innerHeight)}`.slice(0, 300);
}

/**
 * Help and feedback (US-P3-OPS-02 AC1): a message to Karry's support, with the reference of the last error filled in,
 * the app's version, and this device only if the person agrees.
 */
export function HelpPage() {
  const { t } = useTranslation();

  return (
    <div className="flex flex-col gap-6">
      <PageHeader title={t("portal.help.title")} description={t("portal.help.description")} />
      <Card>
        <MessageForm />
      </Card>
    </div>
  );
}

function MessageForm() {
  const { t } = useTranslation();
  const api = useApi();
  const [message, setMessage] = useState("");
  const [reference, setReference] = useState(() => lastReference() ?? "");
  const [shareDevice, setShareDevice] = useState(false);
  const send = useMutation({
    mutationFn: async () => {
      await api.POST("/api/v1/tenancy/feedback", {
        body: { message, page: "/help", reference: reference || null, appVersion: appVersion(), device: shareDevice ? device() : null },
      });
    },
    onSuccess: () => { setMessage(""); },
  });

  return (
    <form className="flex max-w-2xl flex-col items-start gap-4" onSubmit={(event) => { event.preventDefault(); send.mutate(); }}>
      <div className="w-full">
        <TextAreaField
          label={t("portal.help.message")}
          value={message}
          required
          rows={6}
          maxLength={MessageMax}
          onChange={(event) => { setMessage(event.currentTarget.value); send.reset(); }}
        />
      </div>
      <div className="w-full">
        <TextField label={t("portal.help.reference")} description={t("portal.help.referenceHint")} value={reference} maxLength={100} onChange={(event) => { setReference(event.currentTarget.value); }} />
      </div>
      <Checkbox label={t("portal.help.shareDevice")} checked={shareDevice} onChange={(event) => { setShareDevice(event.currentTarget.checked); }} />
      <Button type="submit" loading={send.isPending} disabled={message.trim() === ""}>{t("portal.help.send")}</Button>
      <p role="status" className="font-medium">{send.isSuccess ? t("portal.help.sent") : ""}</p>
    </form>
  );
}
