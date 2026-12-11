import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi } from "../testing/fakeApi";
import { seriousViolations, untranslatedTexts } from "../testing/localization";
import { defaultInputs, estimate, typicalLitresPerMachine } from "./roi";

async function renderRoi(options: { language?: "fr" | "en"; pseudo?: boolean } = {}) {
  const i18n = await createI18n({ language: options.language ?? "en", pseudo: options.pseudo ?? false });
  const auth = await signedInAuth({ platformRole: "operator", givenName: "Ops", familyName: "Karry" });
  render(<App i18n={i18n} auth={auth} api={fakeApi({ permissions: [], operatorTenants: [] }).client} history={createMemoryHistory({ initialEntries: ["/operator/roi"] })} />);
  return screen.findByRole("heading", { name: options.language === "fr" ? "Calculateur d’économies" : "Savings calculator" });
}

describe("the savings arithmetic (US-P3-GRW-02)", () => {
  it("takes a machine's typical diesel when the volume is not known, and prices the saving conservatively", () => {
    const result = estimate({ ...defaultInputs, machines: 10, fuelLitres: 0, fuelPrice: 2, fuelSavingPct: 2, ticketsPerDay: 0 });

    expect(result.fuelLitres).toBe(10 * typicalLitresPerMachine);
    expect(result.fuelSaving).toBeCloseTo(1000, 6);
    expect(result.ticketSaving).toBe(0);
  });

  it("uses the volume it is given, adds the tickets, subtracts the subscription and gives the payback", () => {
    const result = estimate({ ...defaultInputs, fuelLitres: 50_000, fuelPrice: 2, fuelSavingPct: 2, ticketsPerDay: 100, workingDays: 25, ticketValue: 100, ticketSavingPct: 0.2, subscription: 500 });

    expect(result.fuelSaving).toBeCloseTo(2000, 6);
    expect(result.ticketSaving).toBeCloseTo(500, 6);
    expect(result.net).toBeCloseTo(2000, 6);
    expect(result.paybackMonths).toBeCloseTo(0.2, 6);
    expect(result.yearly).toBeCloseTo(24_000, 6);
  });

  it("never shows a negative or invalid input as a saving, and no payback when nothing is saved", () => {
    const result = estimate({ ...defaultInputs, machines: -3, fuelLitres: Number.NaN, ticketsPerDay: Number.NaN, subscription: 100 });

    expect(result.monthly).toBe(0);
    expect(result.paybackMonths).toBeNull();
    expect(result.net).toBe(-100);
  });
});

describe("the savings calculator page in the operator console", () => {
  it("recalculates as the prospect's figures change, and says the assumptions are not measured results", async () => {
    await renderRoi();
    const inputs = screen.getByRole("region", { name: "What the prospect tells you" });

    fireEvent.change(within(inputs).getByRole("spinbutton", { name: "Machines" }), { target: { value: "10" } });
    fireEvent.change(within(inputs).getByRole("spinbutton", { name: "Diesel price a litre" }), { target: { value: "2" } });
    fireEvent.change(within(inputs).getByRole("spinbutton", { name: "Karry subscription a month" }), { target: { value: "300" } });

    const result = screen.getByRole("region", { name: "Estimated result" });
    expect(within(result).getByText("Fuel saved a month").parentElement).toHaveTextContent("1,000");
    expect(within(result).getByText("Payback")).toBeInTheDocument();
    expect(screen.getByText(/not results measured at a pilot/)).toBeInTheDocument();
  });

  it("is reachable from the company list", async () => {
    const i18n = await createI18n({ language: "en", pseudo: false });
    const auth = await signedInAuth({ platformRole: "operator", givenName: "Ops", familyName: "Karry" });
    render(<App i18n={i18n} auth={auth} api={fakeApi({ permissions: [], operatorTenants: [] }).client} history={createMemoryHistory({ initialEntries: ["/operator"] })} />);

    fireEvent.click(await screen.findByRole("link", { name: "Savings calculator" }));

    expect(await screen.findByRole("region", { name: "Estimated result" })).toBeInTheDocument();
  });

  it("is in French and passes the accessibility checks", async () => {
    await renderRoi({ language: "fr" });
    expect(screen.getByRole("spinbutton", { name: "Engins" })).toBeInTheDocument();
    expect(await seriousViolations()).toEqual([]);
  });

  it("has no text outside translation (pseudo-localization)", async () => {
    const i18n = await createI18n({ language: "en", pseudo: true });
    const auth = await signedInAuth({ platformRole: "operator", givenName: "Ops", familyName: "Karry" });
    render(<App i18n={i18n} auth={auth} api={fakeApi({ permissions: [], operatorTenants: [] }).client} history={createMemoryHistory({ initialEntries: ["/operator/roi"] })} />);
    await screen.findAllByRole("spinbutton");
    expect(untranslatedTexts({ isData: (text) => /^[\d\s.,—]+$/.test(text) })).toEqual([]);
  });
});
