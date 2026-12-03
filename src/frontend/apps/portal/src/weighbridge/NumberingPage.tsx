import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { intlLocale, useTranslation } from "@karry/i18n";
import { Button, Card, Checkbox, DataTable, Dialog, EmptyState, ErrorState, PageHeader, PageSkeleton, SelectField, StatusChip, TextField, useToast } from "@karry/ui";
import { DevicesManagePermission, useAccess, useApi, useWithStepUp } from "../app/api";
import { Trail } from "../shell/Trail";
import { useSites } from "../sites/api";
import { blocksKey, numberingChanges, numberingKey, numberingPolicies, useNumberBlocks, useNumbering, type NumberBlock, type NumberingSettings } from "./numbering";

const blockStatus: Record<string, "ok" | "pending" | "error"> = { open: "ok", used: "pending", voided: "error" };

/**
 * The company's ticket numbering (ADR-0043, P3.3): what a desk with no number left may do, whether a desk may issue on
 * a single pass with the stored tare, and the blocks of numbers each desk holds, with voiding what a block has left.
 * Every change asks for a recent sign-in: the policy has legal weight and voided numbers are never issued.
 */
export function NumberingPage() {
  const { t } = useTranslation();
  const numbering = useNumbering();

  return (
    <div className="flex flex-col gap-6">
      <PageHeader
        breadcrumbs={<Trail steps={[{ to: "/settings", label: t("portal.nav.settings") }]} />}
        title={t("portal.numbering.title")}
        description={t("portal.numbering.description")}
      />
      {numbering.isPending && <PageSkeleton />}
      {numbering.isError && <ErrorState onRetry={() => void numbering.refetch()} />}
      {numbering.data && <PolicyForm key={numbering.data.version} held={numbering.data} />}
      <Blocks />
    </div>
  );
}

/** The policy and the stored tare, saved on the version the form was filled from; a newer one is refused (409) and shown. */
function PolicyForm({ held }: { held: NumberingSettings }) {
  const { t } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const [draft, setDraft] = useState({ policy: held.policy, storedTareAllowed: held.storedTareAllowed });
  const changes = numberingChanges(held, draft);

  const save = useMutation({
    mutationFn: async () => withStepUp(async () => {
      let current = held;
      if (changes.policy !== null) {
        current = (await api.PUT("/api/v1/weighbridge/numbering", { params: { header: { "If-Match": current.version } }, body: { policy: changes.policy } })).data ?? current;
      }

      if (changes.storedTare !== null) {
        current = (await api.PUT("/api/v1/weighbridge/numbering/stored-tare", { params: { header: { "If-Match": current.version } }, body: { allowed: changes.storedTare } })).data ?? current;
      }

      return current;
    }),
    onSuccess: (saved) => {
      queryClient.setQueryData(numberingKey, saved);
      toast({ status: "ok", title: t("portal.numbering.saved") });
    },
    onError: () => { void queryClient.invalidateQueries({ queryKey: numberingKey }); },
  });
  const changed = changes.policy !== null || changes.storedTare !== null;

  return (
    <Card>
      <form className="flex flex-col gap-4" noValidate aria-label={t("portal.numbering.policyTitle")} onSubmit={(event) => { event.preventDefault(); save.mutate(); }}>
        <h2 className="text-lg font-semibold">{t("portal.numbering.policyTitle")}</h2>
        <SelectField
          label={t("portal.numbering.policy")}
          description={t("portal.numbering.policyHint")}
          value={draft.policy}
          options={numberingPolicies.map((policy) => ({ value: policy, label: t(`portal.numbering.policy.${policy}`) }))}
          onValueChange={(policy) => { setDraft((current) => ({ ...current, policy })); }}
        />
        <div className="flex flex-col gap-1">
          <Checkbox
            label={t("portal.numbering.storedTare")}
            aria-describedby="numbering-stored-tare-hint"
            checked={draft.storedTareAllowed}
            onChange={(event) => { const allowed = event.currentTarget.checked; setDraft((current) => ({ ...current, storedTareAllowed: allowed })); }}
          />
          <p id="numbering-stored-tare-hint" className="text-sm text-text-muted">{t("portal.numbering.storedTareHint")}</p>
        </div>
        <div>
          <Button type="submit" loading={save.isPending} disabled={!changed}>{t("portal.numbering.save")}</Button>
        </div>
      </form>
    </Card>
  );
}

/** Who holds each block: the site's code and the desk's name, from the lists the person may read. */
function useHolders() {
  const api = useApi();
  const { can } = useAccess();
  const sites = useSites(true);
  const devices = useQuery({
    queryKey: ["identity", "devices"],
    queryFn: async () => (await api.GET("/api/v1/identity/devices")).data ?? [],
    enabled: can(DevicesManagePermission),
  });
  return {
    site: (id: string) => sites.data?.find((s) => s.id === id)?.code ?? "—",
    desk: (id: string) => devices.data?.find((d) => d.id === id)?.name ?? "—",
  };
}

/** The blocks of numbers: open ones, or all of them; what an open block has left can be voided, with the reason. */
function Blocks() {
  const { t, i18n } = useTranslation();
  const [includeClosed, setIncludeClosed] = useState(false);
  const [voiding, setVoiding] = useState<NumberBlock | null>(null);
  const blocks = useNumberBlocks(includeClosed);
  const holders = useHolders();
  const number = (value: number | string) => new Intl.NumberFormat(intlLocale(i18n.language)).format(Number(value));
  const when = (value: string) => new Intl.DateTimeFormat(intlLocale(i18n.language), { dateStyle: "medium", timeStyle: "short" }).format(new Date(value));

  return (
    <Card>
      <div className="flex flex-col gap-4">
        <h2 className="text-lg font-semibold">{t("portal.numbering.blocks")}</h2>
        <Checkbox label={t("portal.numbering.showClosed")} checked={includeClosed} onChange={(event) => { setIncludeClosed(event.currentTarget.checked); }} />
        <DataTable<NumberBlock>
          caption={t("portal.numbering.blocks")}
          rows={blocks.data ?? []}
          rowKey={(b) => b.id}
          loading={blocks.isPending}
          empty={<EmptyState title={t("portal.numbering.noBlocks")} />}
          columns={[
            { key: "site", header: t("portal.numbering.site"), cell: (b) => holders.site(b.siteId) },
            { key: "desk", header: t("portal.numbering.desk"), cell: (b) => holders.desk(b.deviceId) },
            { key: "range", header: t("portal.numbering.range"), cell: (b) => t("portal.numbering.rangeValue", { first: number(b.first), last: number(b.last) }) },
            { key: "next", header: t("portal.numbering.next"), cell: (b) => (b.status === "open" ? number(b.next) : "—") },
            { key: "status", header: t("portal.numbering.status"), cell: (b) => <StatusChip status={blockStatus[b.status] ?? "pending"}>{t(`portal.numbering.status.${b.status}`, { defaultValue: b.status })}</StatusChip> },
            { key: "reserved", header: t("portal.numbering.reservedAt"), cell: (b) => when(b.reservedAt) },
            {
              key: "actions",
              header: t("portal.numbering.actions"),
              cell: (b) => b.status === "open" && (
                <Button variant="secondary" aria-label={t("portal.numbering.voidNamed", { first: number(b.next), last: number(b.last) })} onClick={() => { setVoiding(b); }}>
                  {t("portal.numbering.void")}
                </Button>
              ),
            },
          ]}
        />
      </div>
      {voiding && <VoidDialog block={voiding} onClose={() => { setVoiding(null); }} />}
    </Card>
  );
}

/** Voiding what a block has left: those numbers are never issued; the reason is kept with the voided range. */
function VoidDialog({ block, onClose }: { block: NumberBlock; onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const api = useApi();
  const withStepUp = useWithStepUp();
  const queryClient = useQueryClient();
  const toast = useToast();
  const [reason, setReason] = useState("");
  const number = (value: number | string) => new Intl.NumberFormat(intlLocale(i18n.language)).format(Number(value));
  const voided = useMutation({
    mutationFn: async () => withStepUp(async () => (await api.POST("/api/v1/weighbridge/number-blocks/{blockId}/void", {
      params: { path: { blockId: block.id } }, body: { reason: reason.trim() },
    })).data),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: blocksKey });
      toast({ status: "ok", title: t("portal.numbering.voided") });
      onClose();
    },
  });

  return (
    <Dialog
      open
      onOpenChange={(open) => { if (!open) { onClose(); } }}
      title={t("portal.numbering.voidTitle", { first: number(block.next), last: number(block.last) })}
      description={t("portal.numbering.voidHint")}
      closeLabel={t("common.close")}
      footer={(
        <>
          <Button variant="secondary" onClick={onClose}>{t("portal.numbering.cancel")}</Button>
          <Button loading={voided.isPending} disabled={reason.trim() === ""} onClick={() => { voided.mutate(); }}>{t("portal.numbering.voidConfirm")}</Button>
        </>
      )}
    >
      <TextField label={t("portal.numbering.voidReason")} value={reason} maxLength={200} onChange={(event) => { setReason(event.currentTarget.value); }} />
    </Dialog>
  );
}
