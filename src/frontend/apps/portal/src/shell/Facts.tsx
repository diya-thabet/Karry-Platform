import { useId, type ReactNode } from "react";

export interface Fact {
  label: string;
  value: ReactNode;
  /** Set for the company's own words and codes, so that the browser does not translate them. */
  asWritten?: boolean;
}

/** A record as it is read, not edited: each field's name and value, a dash where there is none (UI review W-11). */
export function Facts({ title, facts, children }: { title: string; facts: Fact[]; children?: ReactNode }) {
  const heading = useId();
  return (
    <section aria-labelledby={heading} className="flex flex-col gap-4 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6">
      <h2 id={heading} className="text-base font-semibold">{title}</h2>
      <dl className="grid gap-x-8 gap-y-4 sm:grid-cols-2">
        {facts.map((fact) => (
          <div key={fact.label}>
            <dt className="text-sm text-text-muted">{fact.label}</dt>
            <dd className="break-words font-medium" translate={fact.asWritten ? "no" : undefined}>{fact.value === null || fact.value === "" ? "—" : fact.value}</dd>
          </div>
        ))}
      </dl>
      {children}
    </section>
  );
}
