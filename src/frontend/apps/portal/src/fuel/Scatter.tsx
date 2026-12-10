import { useTranslation } from "@karry/i18n";
import type { IntervalPoint } from "./dashboardApi";
import { useFuelFormat } from "./format";

const width = 600;
const height = 260;
const margin = 10;

/**
 * Litres per hour (or per kilometre) against the hours (or kilometres) worked, one point per interval. Hour and kilometre
 * machines are plotted apart: their rates are not comparable. An anomaly differs by shape as well as colour. A click
 * opens the machine's intervals below, which is also the keyboard's way in (the machine list).
 */
export function Scatter({ kind, points, onSelect }: { kind: string; points: IntervalPoint[]; onSelect: (assetId: string) => void }) {
  const { t } = useTranslation();
  const format = useFuelFormat();
  const mostUsage = Math.max(...points.map((p) => Number(p.usage)));
  const mostRate = Math.max(...points.map((p) => Number(p.rate)));
  const x = (point: IntervalPoint) => margin + (Number(point.usage) / mostUsage) * (width - 2 * margin);
  const y = (point: IntervalPoint) => height - margin - (Number(point.rate) / mostRate) * (height - 2 * margin);

  return (
    <figure className="flex max-w-2xl flex-col gap-1">
      <figcaption className="text-sm font-medium">{t("portal.fuel.dashboard.scatter.of", { kind })}</figcaption>
      <span className="text-xs text-text-muted">{t("portal.fuel.dashboard.scatter.rate", { kind, most: format.number(mostRate) })}</span>
      <div dir="ltr">
        <svg role="img" aria-label={t("portal.fuel.dashboard.scatter.label", { kind, count: points.length, anomalies: points.filter((p) => p.anomaly).length })}
          viewBox={`0 0 ${String(width)} ${String(height)}`} className="w-full border-b border-s border-divider">
          {points.map((point) => (
            <g key={point.dispenseId} className="cursor-pointer" onClick={() => { onSelect(point.assetId); }}>
              <title>{t("portal.fuel.dashboard.scatter.point", { asset: point.assetCode, usage: format.number(point.usage), rate: format.number(point.rate), kind })}</title>
              <circle cx={x(point)} cy={y(point)} r={8} fill="transparent" />
              {point.anomaly
                ? <path d={`M ${String(x(point))} ${String(y(point) - 6)} l 6 6 l -6 6 l -6 -6 z`} className="text-danger" fill="currentColor" />
                : <circle cx={x(point)} cy={y(point)} r={3} className="text-primary" fill="currentColor" opacity={0.6} />}
            </g>
          ))}
        </svg>
      </div>
      <span className="text-end text-xs text-text-muted">{t("portal.fuel.dashboard.scatter.usage", { kind, most: format.number(mostUsage) })}</span>
    </figure>
  );
}
