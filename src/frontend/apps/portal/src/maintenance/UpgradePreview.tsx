import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import { useAccess, useApi } from "../app/api";

const requestsKey = ["billing", "upgrade-requests"];

/** The company's open request for maintenance, and the call that makes one. */
function useUpgradeRequest(allowed: boolean) {
  const api = useApi();
  const queryClient = useQueryClient();
  const requests = useQuery({
    queryKey: requestsKey,
    queryFn: async () => (await api.GET("/api/v1/billing/upgrade-requests")).data ?? null,
    enabled: allowed,
  });
  const ask = useMutation({
    mutationFn: async () => (await api.POST("/api/v1/billing/upgrade-requests", { body: { feature: "maintenance" } })).data ?? null,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: requestsKey }),
  });
  const open = requests.data?.items.find((request) => request.feature === "maintenance" && !request.closedAt);
  return { loaded: requests.data !== undefined, open, ask };
}

/** The button for the company's administrator, or the date they already asked. */
function AskUpgrade() {
  const { t, i18n } = useTranslation();
  const { can } = useAccess();
  const allowed = can("billing.upgrade.request");
  const { loaded, open, ask } = useUpgradeRequest(allowed);
  if (!allowed) {
    return <p className="text-sm text-text-muted">{t("portal.preview.askAdmin")}</p>;
  }

  if (open) {
    const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(open.requestedAt));
    return <p role="status" className="text-sm font-medium">{t("portal.preview.requested", { day })}</p>;
  }

  return (
    <>
      {ask.isError && <p role="alert" className="text-sm text-critical">{t("common.error.title")}</p>}
      <Button disabled={!loaded || ask.isPending} onClick={() => { ask.mutate(); }}>{t("portal.preview.ask")}</Button>
    </>
  );
}

/** US-P4-GRW-01: what a company without maintenance already records, and how to ask for the upgrade. */
export function UpgradePreview() {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const { can } = useAccess();
  const preview = useQuery({
    queryKey: ["maintenance", "preview"],
    queryFn: async () => (await api.GET("/api/v1/maintenance/preview")).data ?? null,
    enabled: can("maintenance.installations.read"),
  });
  const number = new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 1 });
  return (
    <div className="flex flex-col items-start gap-3">
      {preview.data && (
        <p>{t("portal.preview.figures", { machines: number.format(Number(preview.data.machines)), hours: number.format(Number(preview.data.operatingHours)) })}</p>
      )}
      <p className="text-sm text-text-muted">{t("portal.preview.offer")}</p>
      <AskUpgrade />
    </div>
  );
}
