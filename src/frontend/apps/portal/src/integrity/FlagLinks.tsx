import { Link } from "@tanstack/react-router";
import { useTranslation } from "@karry/i18n";
import type { IntegrityFlag } from "./api";

const style = "text-primary underline underline-offset-4";

/**
 * From a flag to what it is about, as far as it says: the storage that lists the record, the one that lists the refuel it
 * is compared with, and the machine's own consumption (the way down of demo step 4).
 */
export function FlagLinks({ flag }: { flag: IntegrityFlag }) {
  const { t } = useTranslation();
  const { storageId, previousStorageId, assetId } = flag.details;
  return (
    <>
      {storageId && (
        <Link to="/settings/fuel-storages/$storageId" params={{ storageId }} className={style}>{t("portal.fuel.openStorage")}</Link>
      )}
      {previousStorageId && previousStorageId !== storageId && (
        <Link to="/settings/fuel-storages/$storageId" params={{ storageId: previousStorageId }} className={style}>{t("portal.integrity.flags.previousStorage")}</Link>
      )}
      {assetId && <Link to="/assets/$assetId" params={{ assetId }} className={style}>{t("portal.integrity.flags.machine")}</Link>}
    </>
  );
}
