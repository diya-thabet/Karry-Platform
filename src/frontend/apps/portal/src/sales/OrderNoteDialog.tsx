import { useState } from "react";
import { useMutation } from "@tanstack/react-query";
import { FileDown } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, Dialog, TextField, useToast } from "@karry/ui";
import { useApi, useCurrentTenant } from "../app/api";
import { saveFile } from "../imports/api";
import { todayIn, useSites } from "../sites/api";
import type { SalesOrder } from "./orders";

/** Today where the order is delivered: the server cuts the day at the site's midnight. */
function useSiteToday(siteId: string): string {
  const sites = useSites();
  const { tenant } = useCurrentTenant();
  const site = sites.data?.find((s) => s.id === siteId);
  return todayIn(site?.timeZone ?? tenant?.timeZone ?? "UTC");
}

/** Issues and downloads the delivery note of an order's day; each click is a new document with its QR. */
function useOrderNote(orderId: string, day: string) {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const toast = useToast();
  return useMutation({
    mutationFn: async (format: "a5" | "80mm") => (await api.GET("/api/v1/documents/delivery-notes/orders/{orderId}", {
      params: { path: { orderId }, query: { day, format, language: i18n.language } },
      parseAs: "blob",
    })).data,
    onSuccess: (pdf) => {
      if (pdf) {
        saveFile(pdf, `delivery-note-${day}.pdf`);
        toast({ status: "ok", title: t("portal.orders.note.issued") });
      }
    },
  });
}

/** The delivery note of one day of an order (P3.6 slice 10a): the loads weighed that day, without prices. */
export function OrderNoteDialog({ order, name, onClose }: { order: SalesOrder; name: string; onClose: () => void }) {
  const { t } = useTranslation();
  const today = useSiteToday(order.siteId);
  const [chosen, setChosen] = useState<string | null>(null);
  const day = chosen ?? today;
  const issued = useOrderNote(order.id, day);

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { onClose(); } }}
      title={t("portal.orders.note.title", { name })}
      description={t("portal.orders.note.hint")}
      closeLabel={t("common.close")}
      footer={(["a5", "80mm"] as const).map((format) => (
        <Button key={format} variant="secondary" disabled={day === ""} loading={issued.isPending && issued.variables === format} onClick={() => { issued.mutate(format); }}>
          <FileDown aria-hidden className="size-4" />
          {t(`portal.orders.note.pdf.${format}`)}
        </Button>
      ))}
    >
      <TextField type="date" label={t("portal.orders.note.day")} value={day} max={today} onChange={(event) => { setChosen(event.currentTarget.value); }} />
    </Dialog>
  );
}
