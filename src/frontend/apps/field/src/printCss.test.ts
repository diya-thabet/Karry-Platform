// @vitest-environment node
import { readFileSync } from "node:fs";

/** The desk's print CSS, as the browser reads it (P3.5 slice 7, ADR-0045 §13). */
const css = readFileSync(new URL("./index.css", import.meta.url), "utf8");
const printRules = css.slice(css.indexOf("@media print"));

describe("the ticket's print CSS", () => {
  it("hides the ticket on screen", () => {
    expect(css).toMatch(/\.ticket-print \{\s*display: none;\s*\}/);
  });

  it("prints only the ticket, on A5 or an 80 mm roll", () => {
    expect(printRules).toMatch(/body > \*:not\(\.ticket-print\) \{\s*display: none !important;/);
    expect(printRules).toMatch(/\.ticket-print \{\s*display: block;/);
    expect(printRules).toMatch(/\.ticket-print\[data-format="80mm"\] \{\s*width: 74mm;/);
  });
});
