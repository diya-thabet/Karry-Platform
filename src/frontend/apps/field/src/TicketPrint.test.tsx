import { render, screen } from "@testing-library/react";
import { createI18n, I18nProvider } from "@karry/i18n";
import type { DeskTicketRecord } from "@karry/offline";
import { TicketSheet } from "./TicketPrint";

const ticket: DeskTicketRecord = {
  id: "0197abcd-1234-7000-8000-0000000000a1", commandId: "c1", number: { provisionalNumber: "P-0A1B2C3D-4" }, plate: "123 TU 4567",
  direction: "outbound", product: "G-0/31 · Grave 0/31.5", customer: null, driver: "Ali",
  first: { kg: "14250", at: "2026-12-03T07:00:00.000Z" }, second: { kg: "38250", at: "2026-12-03T08:00:00.000Z" },
  netKg: 24000, weighmaster: "Sami Trabelsi (PB-1)", price: { unitPrice: "30.5", currency: "TND", saleUnit: "t", amount: "732.000" },
  flags: ["RULE-WB-07"], signedAt: "2026-12-03T08:00:00.000Z", customerSigned: true,
};

async function sheet(printed: DeskTicketRecord) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  render(<I18nProvider i18n={i18n}><TicketSheet ticket={printed} format="80mm" /></I18nProvider>);
  return screen.getByRole("article", { name: "Weighbridge ticket" });
}

describe("the printed ticket (P3.5 slice 7, ADR-0045 §13)", () => {
  it("shows the number, both weighings, the net, the price and the weighmaster", async () => {
    const printed = await sheet(ticket);

    expect(printed).toHaveAttribute("data-format", "80mm");
    for (const text of ["Provisional No. P-0A1B2C3D-4", "123 TU 4567", "24,000 kg (24.000 t)", "Weighmaster: Sami Trabelsi (PB-1)", "Ali"]) {
      expect(printed).toHaveTextContent(text);
    }
    expect(printed).toHaveTextContent("732.000 TND");
    expect(printed).toHaveTextContent("Signed by the customer or driver at the desk.");
  });

  it("prints no price line from a copy kept without a price", async () => {
    const printed = await sheet({ ...ticket, price: null, number: { number: 102 }, flags: [], customerSigned: false });

    expect(printed).toHaveTextContent("No. 102");
    expect(printed).not.toHaveTextContent("Unit price");
    expect(printed).not.toHaveTextContent("Signed by the customer");
  });
});
