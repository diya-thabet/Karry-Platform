import { Button } from "@karry/ui";

/** A titled set of lines with a button to add one. */
export function LineSet({ legend, add, canAdd = true, children }: { legend: string; add: { label: string; run: () => void }; canAdd?: boolean; children: React.ReactNode }) {
  return (
    <fieldset className="flex flex-col gap-2">
      <legend className="font-medium">{legend}</legend>
      {children}
      <Button variant="secondary" className="self-start" disabled={!canAdd} onClick={add.run}>{add.label}</Button>
    </fieldset>
  );
}
