import { createMemoryHistory } from "@tanstack/react-router";
import { render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi, site } from "../testing/fakeApi";
import type { ConsumptionLine, ConsumptionReport } from "./api";

const reader = ["assets.registry.read", "organization.sites.read"];
const fuelReader = [...reader, "fuel.storages.read"];
const nord = site();
const pel = asset();

const line = (n: number, extra: Partial<ConsumptionLine> = {}): ConsumptionLine => ({
  dispenseId: `0192f0c1-0000-7000-8000-00000000d${String(n).padStart(3, "0")}`, at: `2026-12-0${String(n)}T15:00:00Z`,
  previousDispenseId: "0192f0c1-0000-7000-8000-00000000d000", previousAt: `2026-12-0${String(n - 1)}T15:00:00Z`,
  storageId: "0192f0c1-0000-7000-8000-0000000005a1", previousStorageId: "0192f0c1-0000-7000-8000-0000000005a2",
  litres: 320, usage: 14.7, meterKind: "hours", rate: 21.769, estimated: false, anomaly: false, deviationPercent: 1.2,
  baseline: { source: "asset", median: 17.484, mad: 0.4, samples: 12 }, ...extra,
});

const report: ConsumptionReport = {
  assetId: pel.id, assetCode: pel.code,
  intervals: [line(5, { anomaly: true, deviationPercent: 24.59 }), line(4, { estimated: true, rate: 18 }), line(3, { usage: null, rate: null, baseline: null, deviationPercent: null })],
};

async function renderMachine(permissions: string[], consumption: ConsumptionReport | undefined, language: "fr" | "en" | "ar" | "emk" | "nqo" = "en") {
  const api = fakeApi({ permissions, sites: [nord], assets: [pel], ...(consumption && { consumption }) });
  const i18n = await createI18n({ language, pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/assets/${pel.id}`] })} />);
  return { api, i18n };
}

describe("a machine's fuel consumption (US-P3-FUEL-06, US-P3-FUEL-07)", () => {
  it("lists the intervals, marks the anomaly and the estimate, and explains the anomaly with what to check", async () => {
    await renderMachine(fuelReader, report);

    const table = await screen.findByRole("table", { name: "Fuel consumption" });
    expect(await within(table).findByText("Above normal")).toBeInTheDocument();
    expect(within(table).getByText("Estimated")).toBeInTheDocument();
    expect(within(table).getByText("21.77 L/h")).toBeInTheDocument();
    expect(within(table).getAllByText("17.48 L/h")).toHaveLength(2);
    expect(screen.getByRole("heading", { name: /24\.59 % more fuel than usual/ })).toBeInTheDocument();
    expect(screen.getByText(/17\.484 L\/h was expected, from 12 intervals of this machine/)).toBeInTheDocument();
    expect(screen.getByText("A fault: leak, injectors, filters.")).toBeInTheDocument();
    expect(within(screen.getByRole("article")).getAllByRole("link").map((a) => a.getAttribute("href"))).toEqual(
      ["0192f0c1-0000-7000-8000-0000000005a2", "0192f0c1-0000-7000-8000-0000000005a1"].map((id) => `/settings/fuel-storages/${id}`));
  });

  it("says what is missing when no interval can be worked out", async () => {
    await renderMachine(fuelReader, undefined);

    expect(await screen.findByText(/Two refuels with meter readings are needed/)).toBeInTheDocument();
  });

  it("is not shown, nor asked for, without the right to read fuel", async () => {
    const { api } = await renderMachine(reader, report);

    expect(await screen.findByRole("heading", { name: "Fuel tank" })).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Fuel consumption" })).not.toBeInTheDocument();
    expect(api.requests().some((r) => r.path.endsWith("/consumption"))).toBe(false);
  });

  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("has no serious accessibility violation with an anomaly shown (%s)", async (language) => {
    const { i18n } = await renderMachine(fuelReader, report, language);

    await screen.findByRole("table", { name: i18n.t("portal.fuel.consumption") });
    await screen.findByRole("article");
    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });
});
