import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "@karry/i18n";
import { Button, TextField, useToast } from "@karry/ui";
import { useAccess, useApi } from "../app/api";
import { useFuelFormat } from "../fuel/format";
import { assetKey, assetsKey, AssetsManagePermission, type Asset } from "./api";
import { tankLitres } from "./tankLitres";

/** Saves the tank size (or clears it with null) and shows the machine the API answered, in its page and in the list. */
function useTankWrite(asset: Asset) {
  const { t } = useTranslation();
  const api = useApi();
  const queryClient = useQueryClient();
  const toast = useToast();
  return useMutation({
    mutationFn: async (capacityLitres: number | null) => (await api.PUT("/api/v1/assets/{assetId}/fuel-tank", { params: { path: { assetId: asset.id } }, body: { capacityLitres } })).data,
    onSuccess: async (saved, capacityLitres) => {
      if (saved) {
        queryClient.setQueryData(assetKey(saved.id), saved);
        await queryClient.invalidateQueries({ queryKey: assetsKey, predicate: (query) => typeof query.queryKey[1] === "object" });
      }

      toast({ status: "ok", title: t(capacityLitres === null ? "portal.assets.fuelTankCleared" : "portal.assets.fuelTankSaved") });
    },
  });
}

/**
 * What the machine's own fuel tank holds (US-P3-FUEL-03): a refuel of more than this, with 5 % of tolerance, is flagged
 * for review. Read by everyone who sees the machine; changed by those who manage the register.
 */
export function FuelTankPanel({ asset }: { asset: Asset }) {
  const { t } = useTranslation();
  const { can } = useAccess();
  const format = useFuelFormat();
  const write = useTankWrite(asset);
  const [typed, setTyped] = useState("");
  const current = asset.fuelTankLitres ?? null;
  const litres = tankLitres(typed);

  return (
    <section aria-labelledby="asset-fuel-tank" className="flex max-w-4xl flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)]">
      <h2 id="asset-fuel-tank" className="text-base font-semibold">{t("portal.assets.fuelTank")}</h2>
      <p>{current === null ? t("portal.assets.fuelTankUnset") : t("portal.assets.fuelTankValue", { litres: format.number(current) })}</p>
      {can(AssetsManagePermission) && (
        <form className="flex flex-wrap items-end gap-3" noValidate aria-label={t("portal.assets.fuelTank")} onSubmit={(event) => { event.preventDefault(); if (litres !== null) { write.mutate(litres); } }}>
          <TextField label={t("portal.assets.fuelTankCapacity")} description={t("portal.assets.fuelTankHelp")} inputMode="decimal" value={typed}
            error={typed.trim() !== "" && litres === null ? t("portal.assets.fuelTankInvalid") : undefined} onChange={(event) => { setTyped(event.currentTarget.value); }} />
          <Button type="submit" loading={write.isPending} disabled={litres === null}>{t("portal.assets.fuelTankSave")}</Button>
          {current !== null && <Button variant="secondary" loading={write.isPending} onClick={() => { write.mutate(null); }}>{t("portal.assets.fuelTankClear")}</Button>}
        </form>
      )}
    </section>
  );
}
