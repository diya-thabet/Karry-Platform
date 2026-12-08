import { useState } from "react";
import { useMutation } from "@tanstack/react-query";
import { FileDown } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button, Card, TextField, useToast } from "@karry/ui";
import { useApi } from "../app/api";
import { saveFile } from "../imports/api";

interface Period { siteId: string; from: string; to: string }

/** Downloads the site's tickets of the period for accounting, as CSV or Excel. */
function useTicketExport(period: Period) {
  const { t } = useTranslation();
  const api = useApi();
  const toast = useToast();
  return useMutation({
    mutationFn: async (format: "csv" | "xlsx") => (await api.GET("/api/v1/weighbridge/tickets/export", {
      params: { query: { ...period, format } },
      parseAs: "blob",
    })).data,
    onSuccess: (file, format) => {
      if (file) {
        saveFile(file, `tickets-${period.from}-${period.to}.${format}`);
        toast({ status: "ok", title: t("portal.export.done") });
      }
    },
  });
}

/** The accounting export (US-P3-WB-06): the month so far unless another period is chosen. */
export function TicketExportCard({ siteId, today }: { siteId: string; today: string }) {
  const { t } = useTranslation();
  const [chosen, setChosen] = useState<{ from?: string; to?: string }>({});
  const period = { siteId, from: chosen.from ?? `${today.slice(0, 8)}01`, to: chosen.to ?? today };
  const exported = useTicketExport(period);
  const ready = siteId !== "" && period.from !== "" && period.to !== "";

  return (
    <Card>
      <section aria-labelledby="ticket-export" className="flex flex-col gap-4">
        <div>
          <h2 id="ticket-export" className="text-lg font-semibold">{t("portal.export.title")}</h2>
          <p className="text-text-muted">{t("portal.export.hint")}</p>
        </div>
        <div className="grid max-w-xl gap-3 sm:grid-cols-2">
          <TextField type="date" label={t("portal.export.from")} value={period.from} max={today} onChange={(event) => { setChosen({ ...chosen, from: event.currentTarget.value }); }} />
          <TextField type="date" label={t("portal.export.to")} value={period.to} max={today} onChange={(event) => { setChosen({ ...chosen, to: event.currentTarget.value }); }} />
        </div>
        <div className="flex flex-wrap gap-2">
          {(["csv", "xlsx"] as const).map((format) => (
            <Button key={format} variant="secondary" disabled={!ready} loading={exported.isPending && exported.variables === format} onClick={() => { exported.mutate(format); }}>
              <FileDown aria-hidden className="size-4" />
              {t(`portal.export.${format}`)}
            </Button>
          ))}
        </div>
      </section>
    </Card>
  );
}
