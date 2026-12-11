/**
 * The savings calculator's arithmetic (US-P3-GRW-02): what a company might save in a month, from what sales can ask in a
 * first meeting. Every assumption is an input with a conservative default, shown to the customer; none is a measured
 * result of a pilot (the owner confirms them against the pilot's figures, P3.16).
 */
export interface RoiInputs {
  machines: number;
  /** Litres of diesel a month; 0 or empty means "not known": the machines' typical use is taken. */
  fuelLitres: number;
  fuelPrice: number;
  ticketsPerDay: number;
  ticketValue: number;
  workingDays: number;
  /** What the company would pay Karry a month. */
  subscription: number;
  /** Share of the fuel not accounted for that the records bring back, in per cent. */
  fuelSavingPct: number;
  /** Share of the ticket value lost to wrong or missing tickets that the records bring back, in per cent. */
  ticketSavingPct: number;
}

export interface RoiResult {
  fuelLitres: number;
  fuelSaving: number;
  ticketSaving: number;
  monthly: number;
  net: number;
  /** Months until the subscription is repaid by the savings of one month: null when nothing is saved. */
  paybackMonths: number | null;
  yearly: number;
}

/** Litres a machine of a quarry burns in a month, when the company does not know its fuel volume. */
export const typicalLitresPerMachine = 2500;

export const defaultInputs: RoiInputs = {
  machines: 20,
  fuelLitres: 0,
  fuelPrice: 2,
  ticketsPerDay: 150,
  ticketValue: 120,
  workingDays: 26,
  subscription: 0,
  fuelSavingPct: 2,
  ticketSavingPct: 0.2,
};

const positive = (value: number) => (Number.isFinite(value) && value > 0 ? value : 0);

export function estimate(inputs: RoiInputs): RoiResult {
  const fuelLitres = positive(inputs.fuelLitres) || positive(inputs.machines) * typicalLitresPerMachine;
  const fuelSaving = fuelLitres * positive(inputs.fuelPrice) * (positive(inputs.fuelSavingPct) / 100);
  const ticketSaving = positive(inputs.ticketsPerDay) * positive(inputs.workingDays) * positive(inputs.ticketValue) * (positive(inputs.ticketSavingPct) / 100);
  const monthly = fuelSaving + ticketSaving;
  const subscription = positive(inputs.subscription);
  return {
    fuelLitres,
    fuelSaving,
    ticketSaving,
    monthly,
    net: monthly - subscription,
    paybackMonths: monthly > 0 && subscription > 0 ? subscription / monthly : null,
    yearly: (monthly - subscription) * 12,
  };
}
