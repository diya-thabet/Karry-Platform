/** The paper a desk prints a ticket on (ADR-0045 §2): an A5 sheet, or an 80 mm roll. */
export type PrintFormat = "a5" | "80mm";

const pages: Record<PrintFormat, string> = { a5: "size: A5 portrait; margin: 10mm;", "80mm": "size: 80mm 297mm; margin: 3mm;" };

/**
 * Prints with the page of the format (the print CSS shows only `.ticket-print`). The page size is set for this print
 * only: `@page` cannot change by a class, so a style element is added for the print and removed after it.
 */
export function printWithPage(format: PrintFormat, print: () => void = () => { window.print(); }): void {
  const style = document.createElement("style");
  style.dataset.ticketPage = format;
  style.textContent = `@page { ${pages[format]} }`;
  document.head.append(style);
  try {
    print();
  } finally {
    style.remove();
  }
}
