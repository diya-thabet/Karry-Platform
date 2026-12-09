import { typedNumber } from "../fuel/format";

/** The most a machine's own tank holds, and how fine the figure is (the API's rule, US-P3-FUEL-03). */
const maxTankLitres = 10_000;

/** The litres typed, when they are a tank size: more than 0, at most 10 000, to a tenth of a litre; null otherwise. */
export function tankLitres(text: string): number | null {
  const litres = typedNumber(text);
  if (litres === null) {
    return null;
  }

  if (litres <= 0 || litres > maxTankLitres) {
    return null;
  }

  return Math.round(litres * 10) / 10 === litres ? litres : null;
}
