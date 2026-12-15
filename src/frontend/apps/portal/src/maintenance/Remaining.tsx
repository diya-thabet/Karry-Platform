import { intlLocale, useTranslation } from "@karry/i18n";
import type { FittedPart } from "./installed";

type Estimate = NonNullable<NonNullable<FittedPart["remaining"]>["limiting"]>;

/** How long a part still on the machine has left, and what that was worked out from (US-P4-MNT-04). */
export function Remaining({ fitted }: { fitted: FittedPart }) {
  const { t } = useTranslation();
  if (!fitted.remaining) {
    return <span>—</span>;
  }

  return (
    <span className="flex flex-col gap-1">
      <Headline limiting={fitted.remaining.limiting} />
      <details>
        <summary className="cursor-pointer text-sm text-primary underline-offset-4 hover:underline">{t("portal.installed.showCalculation")}</summary>
        <ul className="mt-1 flex flex-col gap-1 text-sm text-text-muted">
          {fitted.remaining.estimates.map((estimate) => <Calculation key={estimate.input.unit} estimate={estimate} />)}
        </ul>
      </details>
    </span>
  );
}

function Headline({ limiting }: { limiting: Estimate | undefined }) {
  const { t } = useTranslation();
  if (limiting?.days == null) {
    return <span className="text-text-muted">{t("portal.installed.cannotTell")}</span>;
  }

  return (
    <span className="flex flex-col">
      <span className="font-semibold">
        {limiting.why === "overdue" ? t("portal.installed.why.overdue") : t("portal.installed.days", { days: Number(limiting.days) })}
      </span>
      {limiting.input.estimated && <span className="text-sm text-text-muted">{t("portal.installed.estimated")}</span>}
    </span>
  );
}

/** One rating: what was used of it, the usual day, and what they give or why they give nothing. */
function Calculation({ estimate }: { estimate: Estimate }) {
  const { t, i18n } = useTranslation();
  const number = new Intl.NumberFormat(intlLocale(i18n.language), { maximumFractionDigits: 1 });
  const unit = t(`portal.maintenance.unit.${estimate.input.unit}`);
  const { used, rating, rate } = estimate.input;
  const perDay = rate?.perDay == null ? null : Number(rate.perDay);
  const lines = [
    used == null ? null : t("portal.installed.usedOf", { used: number.format(Number(used)), rating: number.format(Number(rating)), unit }),
    estimate.input.estimated ? t("portal.installed.estimatedUse") : null,
    perDay === null ? null : t("portal.installed.perDay", { rate: number.format(perDay), unit }),
    Number(estimate.severity) === 1 ? null : t("portal.installed.severity", { severity: number.format(Number(estimate.severity)) }),
    estimate.why ? t(`portal.installed.why.${estimate.why}`) : t("portal.installed.days", { days: Number(estimate.days) }),
  ];
  return <li>{lines.filter(Boolean).join(" · ")}</li>;
}
