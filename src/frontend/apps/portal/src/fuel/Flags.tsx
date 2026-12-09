import { useTranslation } from "@karry/i18n";
import { StatusChip } from "@karry/ui";

/** The flags a record carries (what the server saw in it), each as a chip in the person's language; an unknown code shows as it is. */
export function Flags({ flags }: { flags: readonly string[] }) {
  const { t } = useTranslation();
  if (flags.length === 0) {
    return <span className="text-text-muted">—</span>;
  }

  return (
    <span className="flex flex-wrap gap-1">
      {flags.map((flag) => <StatusChip key={flag} status="warning">{t(`portal.fuel.flag.${flag}`, { defaultValue: flag })}</StatusChip>)}
    </span>
  );
}
