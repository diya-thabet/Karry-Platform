import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, SelectField, TextField, useToast } from "@karry/ui";
import { useAccess, useApi, useCurrentTenant } from "../app/api";
import { VersionConflict } from "../app/VersionConflict";
import { handlesVersionConflict, isVersionConflict } from "../app/conflicts";
import { useRecordDraft } from "../app/recordDraft";
import { todayIn } from "../sites/api";
import { assetKey, assetsKey, AssetsManagePermission, useAssetTypes, useSiteNames, type Asset, type AssetChangeInput, type AssetInput } from "./api";
import { AssetHeader } from "./AssetHeader";


interface Draft {
  code: string;
  name: string;
  type: string;
  make: string;
  model: string;
  serialNumber: string;
  plate: string;
  year: string;
  acquiredOn: string;
  siteId: string;
}

/** The form of a machine that does not exist yet; its site is chosen here, a move (Place panel) is not. */
const blank: Draft = { code: "", name: "", type: "excavator", make: "", model: "", serialNumber: "", plate: "", year: "", acquiredOn: "", siteId: "" };

/** A field the record may not have, as the form holds it: empty. */
const held = (value: string | number | null | undefined) => String(value ?? "");

function draftOf(asset: Asset | null): Draft {
  if (!asset) {
    return blank;
  }

  const { code, name, type } = asset;
  return {
    ...blank, code, name, type, make: held(asset.make), model: held(asset.model), serialNumber: held(asset.serialNumber), plate: held(asset.plate),
    year: held(asset.year), acquiredOn: held(asset.acquiredOn),
  };
}

export function AssetForm({ asset }: { asset: Asset | null }) {
  const { t } = useTranslation();
  const api = useApi();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const toast = useToast();
  const { can } = useAccess();
  const { tenant } = useCurrentTenant();
  const types = useAssetTypes();
  const { sites } = useSiteNames();
  const editable = can(AssetsManagePermission) && asset?.status !== "disposed";
  // The details and the version they were filled from: a save is applied to it only (If-Match, H-C1). A move, a status,
  // a photo or a label on the same page makes a new version without touching what the person typed.
  const { draft, setDraft, version, accept } = useRecordDraft(asset, draftOf);
  const [checked, setChecked] = useState(false);
  const [conflict, setConflict] = useState(false);
  const set = <K extends keyof Draft>(key: K, value: Draft[K]) => { setDraft((current) => ({ ...current, [key]: value })); };

  const today = todayIn(tenant?.timeZone ?? "UTC");
  const year = draft.year.trim() === "" ? null : /^\d{4}$/.test(draft.year.trim()) ? Number(draft.year) : undefined;
  const siteMissing = asset === null && draft.siteId === "";
  const optional = (text: string) => text.trim() || null;
  const details = (): AssetChangeInput => ({
    name: draft.name, type: draft.type, make: optional(draft.make), model: optional(draft.model), serialNumber: optional(draft.serialNumber),
    plate: optional(draft.plate), year: year ?? null, acquiredOn: draft.acquiredOn || null,
  });

  const save = useMutation({
    meta: handlesVersionConflict,
    mutationFn: async (expected?: string) => {
      if (!asset) {
        return (await api.POST("/api/v1/assets", { body: { ...details(), code: draft.code, siteId: draft.siteId } satisfies AssetInput })).data;
      }

      const tag = expected ?? version;
      return (await api.PUT("/api/v1/assets/{assetId}", {
        params: { path: { assetId: asset.id }, header: tag ? { "If-Match": tag } : {} },
        body: details(),
      })).data;
    },
    onError: (error) => { setConflict(isVersionConflict(error)); },
    onSuccess: async (saved) => {
      if (!saved) {
        return;
      }

      accept(saved);
      setConflict(false);
      await queryClient.invalidateQueries({ queryKey: assetsKey });
      queryClient.setQueryData(assetKey(saved.id), saved);
      toast({ status: "ok", title: t("portal.assets.saved") });
      if (!asset) {
        await navigate({ to: "/assets/$assetId", params: { assetId: saved.id } });
      }
    },
  });

  const submit = () => {
    setChecked(true);
    if (year !== undefined && !siteMissing) {
      save.mutate(undefined);
    }
  };

  const latest = async () => asset ? (await api.GET("/api/v1/assets/{assetId}", { params: { path: { assetId: asset.id } } })).data : undefined;
  // The person chose to save their entries over the other change: from the current version, deliberately.
  const keepMine = async () => {
    const current = await latest();
    if (current) {
      save.mutate(current.version);
    }
  };
  // The person chose the other change: the form shows it and their entries are dropped.
  const showTheirs = async () => {
    const current = await latest();
    if (current) {
      accept(current);
      setConflict(false);
      queryClient.setQueryData(assetKey(current.id), current);
      await queryClient.invalidateQueries({ queryKey: assetsKey });
    }
  };

  const manageable = sites.filter((site) => site.status === "active");
  return (
    <div className="flex max-w-4xl flex-col gap-6">
      <AssetHeader asset={asset} />

      <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6" noValidate onSubmit={(event) => { event.preventDefault(); submit(); }}>
        <fieldset disabled={!editable} className="grid gap-4 md:grid-cols-2">
          <TextField
            label={t("portal.assets.code")}
            description={asset ? t("portal.assets.codeFixed") : t("portal.assets.codeHint")}
            value={draft.code}
            required
            disabled={asset !== null || !editable}
            onChange={(e) => { set("code", e.target.value.toUpperCase()); }}
          />
          <TextField label={t("portal.assets.name")} value={draft.name} required onChange={(e) => { set("name", e.target.value); }} />
          <SelectField
            label={t("portal.assets.type")}
            description={t("portal.assets.typeHint")}
            value={draft.type}
            onValueChange={(value) => { set("type", value); }}
            options={(types.data ?? []).map((type) => ({ value: type.code, label: t(`portal.assets.type.${type.code}`) }))}
            disabled={!editable}
          />
          {asset === null && (
            <SelectField
              label={t("portal.assets.site")}
              value={draft.siteId || undefined}
              placeholder={t("portal.assets.chooseSite")}
              error={checked && siteMissing ? t("portal.assets.siteRequired") : undefined}
              onValueChange={(value) => { set("siteId", value); }}
              options={manageable.map((site) => ({ value: site.id, label: site.name }))}
              disabled={!editable}
            />
          )}
          <TextField label={t("portal.assets.make")} value={draft.make} onChange={(e) => { set("make", e.target.value); }} />
          <TextField label={t("portal.assets.model")} value={draft.model} onChange={(e) => { set("model", e.target.value); }} />
          <TextField label={t("portal.assets.serialNumber")} value={draft.serialNumber} onChange={(e) => { set("serialNumber", e.target.value.toUpperCase()); }} />
          <TextField label={t("portal.assets.plate")} value={draft.plate} onChange={(e) => { set("plate", e.target.value.toUpperCase()); }} />
          <TextField
            label={t("portal.assets.year")}
            inputMode="numeric"
            value={draft.year}
            error={checked && year === undefined ? t("portal.assets.yearInvalid") : undefined}
            onChange={(e) => { set("year", e.target.value); }}
          />
          <TextField label={t("portal.assets.acquiredOn")} type="date" max={today} value={draft.acquiredOn} onChange={(e) => { set("acquiredOn", e.target.value); }} />
        </fieldset>

        {conflict && <VersionConflict busy={save.isPending} onKeepMine={() => void keepMine()} onShowTheirs={() => void showTheirs()} />}

        {editable && (
          <div>
            <Button type="submit" loading={save.isPending}>{asset ? t("portal.assets.save") : t("portal.assets.create")}</Button>
          </div>
        )}
      </form>
    </div>
  );
}
