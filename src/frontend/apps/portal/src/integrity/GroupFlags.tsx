import { useTranslation } from "@karry/i18n";
import { Button, Checkbox } from "@karry/ui";
import type { IntegrityFlag } from "./api";
import { useOpenCase } from "./openCase";

/** The box that puts a flag into the case about to be opened. */
export function GroupBox({ flag, checked, onChange }: { flag: IntegrityFlag; checked: boolean; onChange: () => void }) {
  const { t } = useTranslation();
  // Named after its flag: a list of boxes all called the same tells a screen reader user nothing.
  const name = t("portal.integrity.case.groupNamed", { rule: t(`portal.integrity.rule.${flag.rule}.title`, { defaultValue: flag.rule }), at: new Date(flag.openedAt) });
  return <Checkbox label={t("portal.integrity.case.group")} aria-label={name} checked={checked} onChange={onChange} />;
}

/** Opens the one case; a case holds the flags of one site only, as the server insists. */
export function GroupBar({ flags }: { flags: IntegrityFlag[] }) {
  const { t } = useTranslation();
  const open = useOpenCase();
  const oneSite = new Set(flags.map((flag) => flag.siteId)).size === 1;
  return (
    <div className="flex flex-wrap items-center gap-3">
      <Button loading={open.isPending} disabled={!oneSite} onClick={() => { open.mutate(flags); }}>
        {t("portal.integrity.case.groupOpen", { count: flags.length })}
      </Button>
      {!oneSite && <span className="text-sm text-text-muted">{t("portal.integrity.case.groupSites")}</span>}
    </div>
  );
}
