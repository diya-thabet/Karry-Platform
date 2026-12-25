import type { ChangeEvent } from "react";

/** The card a truck's or a hauler's form stands on. */
export const card = "flex flex-col gap-6 rounded-xl border-[length:var(--karry-border-width)] border-divider bg-surface p-5 shadow-[var(--karry-card-shadow)] md:p-6";

/** An input's change handler that hands its text to `set`. */
export const onText = (set: (value: string) => void) => (event: ChangeEvent<HTMLInputElement>) => { set(event.target.value); };
