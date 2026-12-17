import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi } from "../testing/fakeApi";
import { fittedPart } from "../testing/fake/factories";
import { drawing, lifeRows } from "./wear";

const machine = asset();
const estimate = (days: number) => ({ input: { unit: "days", rating: 100, used: 100 - days }, severity: 1, days });
const soon = { ...fittedPart({ assetId: machine.id, partName: "Jaw plate", position: "left" }, { remaining: { estimates: [estimate(10)], limiting: estimate(10), formulaVersion: "rul-1" } }), id: "soon" };
const unknown = { ...fittedPart({ assetId: machine.id, partName: "Belt", position: "main" }, { remaining: { estimates: [{ input: { unit: "hours", rating: 250 }, severity: 1, why: "no_reading" }], formulaVersion: "rul-1" } }), id: "unknown" };
const wear = {
  installationId: "soon", partName: "Jaw plate", position: "left", unit: "days", rating: 100, today: "2027-01-10",
  points: [{ day: "2026-10-12", used: 0, estimated: false }, { day: "2027-01-10", used: 90, estimated: true }],
  projectedEnd: "2027-01-20", why: null, orderBy: "2027-01-03", formulaVersion: "rul-1",
};

describe("wear charts (US-P4-ANA-01)", () => {
  it("lists the parts soonest first with those that cannot be told last, and opens a part's chart with its table", async () => {
    const api = fakeApi({ permissions: ["maintenance.installations.read", "assets.registry.read"], assets: [machine], fitted: [unknown, soon], trajectories: [wear] });
    const i18n = await createI18n({ language: "en", pseudo: false });
    const auth = await signedInAuth({ stepUp: true });
    render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [`/assets/${machine.id}`] })} />);

    const bars = await screen.findByRole("list", { name: "Days left, soonest first" });
    const rows = within(bars).getAllByRole("listitem");
    expect(rows[0]).toHaveTextContent("Jaw plate · left");
    expect(rows[1]).toHaveTextContent("no meter reading to count from");

    fireEvent.click(within(bars).getByRole("button", { name: "Wear chart of Jaw plate · left" }));
    const dialog = await screen.findByRole("dialog");

    expect(await within(dialog).findByRole("img", { name: "Use of Jaw plate over time" })).toBeInTheDocument();
    expect(within(dialog).getByTestId("order-line")).toBeInTheDocument();
    expect(within(dialog).getByText(/Order by/)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByText("Show the figures", { selector: "summary" }));
    expect(within(dialog).getByRole("row", { name: /90 / })).toHaveTextContent("Estimated");
    expect((await axe.run(dialog, { rules: { "color-contrast": { enabled: false }, region: { enabled: false } } })).violations).toEqual([]);
  });

  it("draws time from the reading side and ends the projection at the rating", () => {
    const left = drawing(wear, false);
    const right = drawing(wear, true);

    expect(left.history[0]?.from.x).toBe(0);
    expect(right.history[0]?.from.x).toBe(left.width);
    expect(left.projection?.to).toEqual({ x: left.width, y: left.ratingY });
    expect(lifeRows([unknown, soon]).map((row) => row.days)).toEqual([10, null]);
  });
});
