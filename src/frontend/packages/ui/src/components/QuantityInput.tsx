import { useId, useState, type InputHTMLAttributes, type ReactNode } from "react";
import { cn } from "../cn";
import { controlClasses, FieldFrame, useFieldIds, type FieldProps } from "./TextField";

/** Material state of a volume (ADR-0010, API code): the same m³ weighs very differently banked, loose or compacted. */
export type MaterialState = "bank" | "loose" | "compacted";

/** A unit the person can pick: its API code, the symbol shown next to the number and the name announced with it. */
export interface QuantityUnit {
  value: string;
  symbol: string;
  label: string;
  /** Only m³ carries a material state, and it always does. */
  hasState?: boolean;
}

export interface QuantityStateOption {
  value: MaterialState;
  label: string;
}

/** A factor a conversion used ("Loose density", "1.6 t/m³"), shown on tap (US-P1-UNI-01 AC4). */
export interface QuantityFactor {
  name: string;
  label: ReactNode;
  value: ReactNode;
}

export interface QuantityInputProps extends FieldProps, Omit<InputHTMLAttributes<HTMLInputElement>, "type" | "value" | "onChange"> {
  /** The typed text: kept as a string so no precision is lost (the API takes decimals as text). */
  value: string;
  onValueChange?: (value: string) => void;
  /** The units offered; with one, it is shown fixed, with more, as a toggle. */
  units: readonly QuantityUnit[];
  /** The selected unit's `value`. */
  unit: string;
  onUnitChange?: (unit: string) => void;
  unitGroupLabel?: string;
  /** The states offered while the selected unit has one. */
  states?: readonly QuantityStateOption[];
  state?: MaterialState | undefined;
  onStateChange?: (state: MaterialState) => void;
  stateGroupLabel?: string;
  /** Factors behind a converted value; a button reveals them (none: no button). */
  factors?: readonly QuantityFactor[] | undefined;
  factorsLabel?: string;
}

const toggleClasses =
  "min-h-[var(--karry-control-height)] min-w-14 px-3 font-semibold first:rounded-s-md last:rounded-e-md " +
  "border-[length:var(--karry-border-width)] border-border -ms-[var(--karry-border-width)] first:ms-0 " +
  "bg-surface text-text aria-pressed:bg-primary aria-pressed:text-primary-text aria-pressed:border-primary disabled:cursor-not-allowed disabled:opacity-60";

function Toggle<T extends string>(props: { label: string | undefined; options: readonly { value: T; text: string; name: string }[]; selected: T | undefined; onSelect?: ((value: T) => void) | undefined; disabled?: boolean | undefined }) {
  return (
    <div role="group" aria-label={props.label} className="flex">
      {props.options.map((option) => (
        <button
          key={option.value}
          type="button"
          className={toggleClasses}
          aria-pressed={option.value === props.selected}
          // Spoken as "m³ cubic metres": the name keeps the visible symbol, for voice control (WCAG 2.5.3).
          aria-label={option.name === option.text ? undefined : `${option.text} ${option.name}`}
          disabled={props.disabled}
          onClick={() => { props.onSelect?.(option.value); }}
        >
          {option.text}
        </button>
      ))}
    </div>
  );
}

interface ChoiceProps<T> {
  label: string | undefined;
  onChange: ((value: T) => void) | undefined;
  disabled: boolean | undefined;
}

/** The unit next to the number: fixed when there is one, a toggle when there are more. */
function UnitChoice({ label, units, selected, onChange, disabled }: ChoiceProps<string> & { units: readonly QuantityUnit[]; selected: QuantityUnit | undefined }) {
  if (units.length > 1) {
    return <Toggle label={label} options={units.map((u) => ({ value: u.value, text: u.symbol, name: u.label }))} selected={selected?.value} onSelect={onChange} disabled={disabled} />;
  }

  return selected && (
    <span className="flex min-w-14 items-center justify-center rounded-md bg-background px-2 font-semibold text-text" aria-label={selected.label}>
      {selected.symbol}
    </span>
  );
}

/** The material state of a volume: a toggle when it can be changed, its name otherwise. */
function StateChoice({ label, states = [], selected, onChange, disabled }: ChoiceProps<MaterialState> & { states: readonly QuantityStateOption[] | undefined; selected: MaterialState | undefined }) {
  if (states.length === 0) {
    return null;
  }

  return states.length > 1 && onChange
    ? <Toggle label={label} options={states.map((s) => ({ value: s.value, text: s.label, name: s.label }))} selected={selected} onSelect={onChange} disabled={disabled} />
    : <p className="text-sm font-semibold text-text-muted" data-material-state={selected}>{states.find((s) => s.value === selected)?.label ?? selected}</p>;
}

/** The factors behind a converted value, shown on tap. Always mounted: they stay open while the value is recalculated. */
function Factors({ label, factors = [] }: { label: string | undefined; factors: readonly QuantityFactor[] | undefined }) {
  const id = useId();
  const [shown, setShown] = useState(false);
  if (factors.length === 0) {
    return null;
  }

  return (
    <div className="flex flex-col gap-1">
      <button
        type="button"
        className="self-start text-sm font-semibold text-primary underline-offset-4 hover:underline"
        aria-expanded={shown}
        aria-controls={id}
        onClick={() => { setShown((before) => !before); }}
      >
        {label}
      </button>
      {shown && (
        <dl id={id} className="grid grid-cols-[auto_1fr] gap-x-4 text-sm">
          {factors.map((factor) => (
            <div key={factor.name} className="contents" data-factor={factor.name}>
              <dt className="text-text-muted">{factor.label}</dt>
              <dd className="tabular-nums">{factor.value}</dd>
            </div>
          ))}
        </dl>
      )}
    </div>
  );
}

/**
 * Quantity entry and display (US-P1-OFF-05, US-P1-UNI-01 AC4): a decimal keypad on tablets, the unit always visible
 * and announced, a unit toggle and for volumes the material state. A converted value can reveal the factors behind it
 * on tap. A bare number is never shown without its unit (invariant); converting is the caller's job (units engine).
 */
export function QuantityInput({
  label, description, error, value, onValueChange, units, unit, onUnitChange, unitGroupLabel, states, state, onStateChange, stateGroupLabel,
  factors, factorsLabel, className, readOnly, disabled, ...props
}: QuantityInputProps) {
  const ids = useFieldIds(error, description);
  const selected = units.find((u) => u.value === unit) ?? units[0];

  return (
    <FieldFrame label={label} description={description} error={error} {...ids}>
      <div className="flex flex-wrap items-stretch gap-2">
        <input
          id={ids.id}
          className={cn(controlClasses, "min-w-24 flex-1 text-end tabular-nums", className)}
          inputMode="decimal"
          autoComplete="off"
          value={value}
          readOnly={readOnly}
          disabled={disabled}
          onChange={(event) => { onValueChange?.(event.target.value); }}
          aria-describedby={ids.describedBy}
          aria-invalid={error ? true : undefined}
          {...props}
        />
        <UnitChoice label={unitGroupLabel} units={units} selected={selected} onChange={onUnitChange} disabled={disabled} />
      </div>
      {selected?.hasState === true && <StateChoice label={stateGroupLabel} states={states} selected={state} onChange={onStateChange} disabled={disabled} />}
      <Factors label={factorsLabel} factors={factors} />
    </FieldFrame>
  );
}
