import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { intlLocale, useTranslation } from "@karry/i18n";
import type { components } from "@karry/api-client";
import { Button } from "@karry/ui";
import { useApi } from "../app/api";

type Lead = components["schemas"]["UpgradeLead"];

const leadsKey = ["operator", "upgrade-leads"];

function LeadRow({ lead }: { lead: Lead }) {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const queryClient = useQueryClient();
  const close = useMutation({
    mutationFn: async () => (await api.POST("/api/v1/billing/tenants/{tenantId}/upgrade-requests/{requestId}/close", {
      params: { path: { tenantId: lead.tenantId, requestId: lead.request.id } },
    })).data ?? null,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: leadsKey }),
  });
  const day = new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium" }).format(new Date(lead.request.requestedAt));
  return (
    <li className="flex flex-wrap items-center justify-between gap-3">
      <span>
        <Link to="/operator/companies/$tenantId" params={{ tenantId: lead.tenantId }} className="font-semibold text-primary underline-offset-4 hover:underline" translate="no">{lead.company}</Link>
        {` · ${t(`features.${lead.request.feature}`)} · ${day}`}
      </span>
      {close.isError && <span role="alert" className="text-sm text-critical">{t("common.error.title")}</span>}
      <Button variant="secondary" disabled={close.isPending} onClick={() => { close.mutate(); }}>
        {t("portal.operator.leadClose", { company: lead.company })}
      </Button>
    </li>
  );
}

/** US-P4-GRW-01 AC2: the companies asking for a feature their plan lacks, until an operator closes each request. */
export function UpgradeLeads() {
  const { t } = useTranslation();
  const api = useApi();
  const leads = useQuery({ queryKey: leadsKey, queryFn: async () => (await api.GET("/api/v1/billing/upgrade-leads")).data ?? null });
  if (!leads.data || leads.data.items.length === 0) {
    return null;
  }

  return (
    <section aria-labelledby="upgrade-leads" className="flex flex-col gap-3">
      <h2 id="upgrade-leads" className="text-base font-semibold">{t("portal.operator.leads")}</h2>
      <ul aria-labelledby="upgrade-leads" className="flex flex-col gap-2">
        {leads.data.items.map((lead) => <LeadRow key={lead.request.id} lead={lead} />)}
      </ul>
    </section>
  );
}
