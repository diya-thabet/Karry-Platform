import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import { untranslatedTexts } from "../testing/localization";

const reader = ["fuel.storages.read", "organization.sites.read"];

async function open(api: ReturnType<typeof fakeApi>, pseudo = false) {
  const i18n = await createI18n({ language: "en", pseudo });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: ["/settings/fuel-storages"] })} />);
}

describe("fuel prices (US-P3-INT-02, ADR-0053)", () => {
  it("sets a month's price in the company's currency and lists it", async () => {
    const api = fakeApi({ permissions: [...reader, "fuel.prices.manage"], sites: [site()] });
    await open(api);

    const form = await screen.findByRole("form", { name: "Set a price" });
    const send = within(form).getByRole("button", { name: "Set a price" });
    expect(send).toBeDisabled();
    fireEvent.change(within(form).getByLabelText("Month"), { target: { value: "2026-11" } });
    fireEvent.change(within(form).getByRole("textbox", { name: "Price per litre" }), { target: { value: "1,2575" } });
    await vi.waitFor(() => { expect(within(form).getByRole("textbox", { name: "Currency" })).not.toHaveValue(""); });
    fireEvent.change(within(form).getByRole("textbox", { name: "Currency" }), { target: { value: "tnd" } });
    expect((await axe.run(form, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
    fireEvent.click(send);

    const table = await screen.findByRole("table", { name: "Fuel price" });
    expect(within(table).getByText(/1\.2575/)).toBeInTheDocument();
    expect(api.writes()).toEqual([{ method: "POST", path: "/api/v1/fuel/prices", body: { month: "2026-11-01", pricePerLitre: 1.2575, currency: "TND" } }]);
  });

  it("is not shown to someone who may not set it", async () => {
    await open(fakeApi({ permissions: reader, sites: [site()] }));

    expect(await screen.findByRole("heading", { level: 1, name: "Fuel storages" })).toBeInTheDocument();
    expect(screen.queryByRole("form", { name: "Set a price" })).not.toBeInTheDocument();
  });

  it("writes everything it shows through translation (TC-P1-OFF-007)", async () => {
    await open(fakeApi({ permissions: [...reader, "fuel.prices.manage"], sites: [site()] }), true);

    await vi.waitFor(() => { expect(document.querySelector('input[type="month"]')).not.toBeNull(); });
    const card = document.querySelector('input[type="month"]')?.closest("form")?.parentElement;
    expect(untranslatedTexts({ root: card as Node })).toEqual([]);
  });
});
