import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { asset, fakeApi, site } from "../testing/fakeApi";
import { tankLitres } from "./tankLitres";

const manager = ["assets.registry.read", "assets.registry.manage", "organization.sites.read"];
const reader = ["assets.registry.read", "organization.sites.read"];
const nord = site();
const pel = asset();

async function renderAt(path: string, api: ReturnType<typeof fakeApi>) {
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
}

describe("the tank a machine carries (US-P3-FUEL-03)", () => {
  it.each([
    ["450", 450], ["450,5", 450.5], ["10 000", 10000], ["0,1", 0.1],
  ])("reads %s as a tank size of %s litres", (typed, litres) => {
    expect(tankLitres(typed)).toBe(litres);
  });

  it.each(["", "0", "-5", "10 000,1", "450,55", "abc", "12e3"])("does not read %j as a tank size", (typed) => {
    expect(tankLitres(typed)).toBeNull();
  });

  it("sets the size with a decimal comma, shows it, then clears it", async () => {
    const api = fakeApi({ permissions: manager, sites: [nord], assets: [pel] });
    await renderAt(`/assets/${pel.id}`, api);

    expect(await screen.findByText(/Tank size not set/)).toBeInTheDocument();
    const field = await screen.findByRole("textbox", { name: /Tank size \(L\)/ });
    fireEvent.change(field, { target: { value: "450,55" } });
    expect(await screen.findByText("Enter a size above 0 and up to 10 000 litres, with one decimal at most.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save the tank size" })).toBeDisabled();

    fireEvent.change(field, { target: { value: "450,5" } });
    fireEvent.click(screen.getByRole("button", { name: "Save the tank size" }));
    expect(await screen.findByText("Tank size saved")).toBeInTheDocument();
    expect(await screen.findByText("The machine's tank holds 450.5 L.")).toBeInTheDocument();
    expect(api.writes().at(-1)).toMatchObject({ method: "PUT", path: `/api/v1/assets/${pel.id}/fuel-tank`, body: { capacityLitres: 450.5 } });

    fireEvent.click(screen.getByRole("button", { name: "Clear the tank size" }));
    expect(await screen.findByText("Tank size cleared")).toBeInTheDocument();
    expect(await screen.findByText(/Tank size not set/)).toBeInTheDocument();
    expect(api.writes().at(-1)).toMatchObject({ body: { capacityLitres: null } });
  });

  it("shows the size to a reader without any control, and has no serious accessibility violation", async () => {
    const api = fakeApi({ permissions: reader, sites: [nord], assets: [{ ...pel, fuelTankLitres: 400 }] });
    await renderAt(`/assets/${pel.id}`, api);

    expect(await screen.findByText("The machine's tank holds 400 L.")).toBeInTheDocument();
    expect(screen.queryByRole("textbox", { name: /Tank size/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /tank size/ })).not.toBeInTheDocument();
    const results = await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } });
    expect(results.violations).toEqual([]);
  });
});
