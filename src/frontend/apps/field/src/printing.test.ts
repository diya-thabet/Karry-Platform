import { printWithPage } from "./printing";

const pageStyle = () => document.head.querySelector<HTMLStyleElement>("style[data-ticket-page]");

describe("printing a ticket (P3.5 slice 7, ADR-0045 §13)", () => {
  it("sets the page of the format for the print only", () => {
    const seen: (string | null)[] = [];

    printWithPage("80mm", () => { seen.push(pageStyle()?.textContent ?? null); });
    printWithPage("a5", () => { seen.push(pageStyle()?.textContent ?? null); });

    expect(seen).toEqual(["@page { size: 80mm 297mm; margin: 3mm; }", "@page { size: A5 portrait; margin: 10mm; }"]);
    expect(pageStyle()).toBeNull();
  });

  it("removes the page even when the print fails", () => {
    expect(() => { printWithPage("a5", () => { throw new Error("no printer"); }); }).toThrow("no printer");
    expect(pageStyle()).toBeNull();
  });

  it("prints with the browser's dialog by default", () => {
    const print = vi.spyOn(window, "print").mockImplementation(() => undefined);

    printWithPage("a5");

    expect(print).toHaveBeenCalledOnce();
    print.mockRestore();
  });
});
