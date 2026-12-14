import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, useToast } from "@karry/ui";
import { useApi } from "../app/api";
import { VersionConflict } from "../app/VersionConflict";
import { handlesVersionConflict, isVersionConflict } from "../app/conflicts";
import { useRecordDraft } from "../app/recordDraft";
import { partKey, partsKey, type Part, type PartInput } from "./api";
import { draftOf, inputOf, type PartDraft } from "./partDraft";
import { IdentityFields, SupplyFields } from "./PartFields";

/** The form of a part, new or known; a save is applied to the version the form was filled from (H-C1). */
export function PartForm({ part }: { part: Part | null }) {
  const { t } = useTranslation();
  const { draft, setDraft, version, accept } = useRecordDraft(part, draftOf);
  const [checked, setChecked] = useState(false);
  const save = useSavePart(part, accept);
  const onChange = (change: Partial<PartDraft>) => { setDraft((current) => ({ ...current, ...change })); };

  const submit = () => {
    setChecked(true);
    const body = inputOf(draft);
    if (body) {
      save.mutate(body, version);
    }
  };

  return (
    <form className="flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6"
      noValidate onSubmit={(event) => { event.preventDefault(); submit(); }}>
      <IdentityFields draft={draft} onChange={onChange} checked={checked} />
      <SupplyFields draft={draft} onChange={onChange} checked={checked} />
      {save.conflict && <VersionConflict onKeepMine={() => { void save.keepMine(inputOf(draft)); }} onShowTheirs={() => { void save.showTheirs(); }} busy={save.busy} />}
      <div>
        <Button type="submit" loading={save.busy}>{t(part ? "portal.maintenance.save" : "portal.maintenance.add")}</Button>
      </div>
    </form>
  );
}

/** Saving a part, and the two ways out when someone else changed it meanwhile. */
function useSavePart(part: Part | null, accept: (saved: Part) => void) {
  const { t } = useTranslation();
  const api = useApi();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const toast = useToast();
  const [conflict, setConflict] = useState(false);
  const refresh = async (saved: Part) => {
    await queryClient.invalidateQueries({ queryKey: partsKey });
    queryClient.setQueryData(partKey(saved.id), saved);
  };

  const save = useMutation({
    meta: handlesVersionConflict,
    mutationFn: async ({ body, expected }: { body: PartInput; expected: string | undefined }) => (part
      ? (await api.PUT("/api/v1/maintenance/component-types/{componentTypeId}", {
        params: { path: { componentTypeId: part.id }, header: expected ? { "If-Match": expected } : {} }, body,
      })).data
      : (await api.POST("/api/v1/maintenance/component-types", { body })).data),
    onError: (error) => { setConflict(isVersionConflict(error)); },
    onSuccess: async (saved) => {
      if (!saved) {
        return;
      }

      accept(saved);
      setConflict(false);
      await refresh(saved);
      toast({ status: "ok", title: t("portal.maintenance.saved") });
      if (!part) {
        await navigate({ to: "/maintenance/parts/$partId", params: { partId: saved.id } });
      }
    },
  });

  const latest = async () => part
    ? (await api.GET("/api/v1/maintenance/component-types/{componentTypeId}", { params: { path: { componentTypeId: part.id } } })).data
    : undefined;

  return {
    conflict,
    busy: save.isPending,
    mutate: (body: PartInput, expected: string | undefined) => { save.mutate({ body, expected }); },
    /** The person chose their entries over the other change: saved from the current version, deliberately. */
    keepMine: async (body: PartInput | null) => {
      const current = await latest();
      if (current && body) {
        save.mutate({ body, expected: current.version });
      }
    },
    /** The person chose the other change: the form shows it and their entries are dropped. */
    showTheirs: async () => {
      const current = await latest();
      if (current) {
        accept(current);
        setConflict(false);
        await refresh(current);
      }
    },
  };
}
