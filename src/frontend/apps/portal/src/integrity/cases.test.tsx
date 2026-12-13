import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi, site } from "../testing/fakeApi";
import type { IntegrityFlag } from "./api";

const reader = ["integrity.flags.read", "organization.sites.read"];
const handler = [...reader, "integrity.cases.manage", "integrity.flags.settle"];
const nord = site();

const flag: IntegrityFlag = {
  id: "0192f0c1-0000-7000-8000-00000000f001", rule: "RULE-FUEL-05", severity: "high", subject: { type: "fuel_dispense", id: "0192f0c1-0000-7000-8000-00000000d001" },
  key: "consumption", siteId: nord.id, related: [], evidence: [], openedAt: "2026-12-05T08:00:00Z", closedAt: null, closeReason: null,
  details: { asset: "CAM-2", meterKind: "km", rate: "0.8", expected: "0.5", percent: "60", source: "asset", samples: "9", estimated: "no" },
};

async function renderAt(path: string, permissions: string[], language: "fr" | "en" | "ar" | "emk" | "nqo" = "en", flags: IntegrityFlag[] = [flag]) {
  const api = fakeApi({ permissions, sites: [nord], integrityFlags: flags });
  const i18n = await createI18n({ language, pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: [path] })} />);
  return { api, i18n };
}

describe("integrity cases (US-P3-INT-01 AC3)", () => {
  it("opens a case from a flag, takes it, comments and resolves it", async () => {
    const { api } = await renderAt("/assets/integrity", handler);

    fireEvent.click(await screen.findByRole("button", { name: "Open a case" }));
    expect(await screen.findByRole("heading", { level: 1, name: "Fuel use far above normal" })).toBeInTheDocument();
    fireEvent.click(await screen.findByRole("button", { name: "Take it" }));
    expect(await screen.findByText("Yours to handle")).toBeInTheDocument();
    fireEvent.change(screen.getByRole("textbox", { name: "Comment" }), { target: { value: "The hose leaks." } });
    fireEvent.click(screen.getByRole("button", { name: "Add the comment" }));
    expect(await screen.findByText("The hose leaks.", { selector: "span" })).toBeInTheDocument();
    fireEvent.change(screen.getByRole("textbox", { name: "What happened" }), { target: { value: "Hose replaced." } });
    fireEvent.click(screen.getByRole("button", { name: "Resolve and close its flags" }));

    expect(await screen.findByText("Case resolved: explained")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Take it" })).not.toBeInTheDocument();
    expect(api.writes().map((w) => `${w.method} ${w.path.split("/").at(-1) ?? ""}`)).toEqual([
      "POST cases", "PUT assignee", "POST comments", "POST resolve",
    ]);
  });

  it("gives a case to a colleague who may handle it, and names them", async () => {
    const { api } = await renderAt("/assets/integrity", handler);

    fireEvent.click(await screen.findByRole("button", { name: "Open a case" }));
    const give = await screen.findByRole("button", { name: "Give the case" });
    expect(give).toBeDisabled();
    fireEvent.click(await screen.findByRole("combobox", { name: "Give to" }));
    fireEvent.click(await screen.findByRole("option", { name: "Awa Camara" }));
    fireEvent.click(give);

    expect(await screen.findByText("Handled by Awa Camara")).toBeInTheDocument();
    expect(api.writes().at(-1)?.body).toEqual({ assignee: "colleague-1" });
  });

  const second: IntegrityFlag = { ...flag, id: "0192f0c1-0000-7000-8000-00000000f002", details: { ...flag.details, asset: "CAM-3" } };

  async function pickBoth(flags: IntegrityFlag[]) {
    const rendered = await renderAt("/assets/integrity", handler, "en", flags);
    for (const box of await screen.findAllByRole("checkbox", { name: /^Group: Fuel use far above normal, / })) {
      fireEvent.click(box);
    }

    return rendered;
  }

  it("opens one case about several flags of a site", async () => {
    const { api } = await pickBoth([flag, second]);

    fireEvent.click(screen.getByRole("button", { name: "Open one case (2)" }));

    expect(await screen.findByRole("heading", { level: 1, name: "Fuel use far above normal" })).toBeInTheDocument();
    expect(api.writes()[0]?.body).toEqual({ title: "Fuel use far above normal", flagIds: [flag.id, second.id], assignee: null });
  });

  it("does not group flags of two sites", async () => {
    await pickBoth([flag, { ...second, siteId: "0192f0c1-0000-7000-8000-00000000aaaa" }]);

    expect(screen.getByText("A case holds the flags of one site only.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Open one case (2)" })).toBeDisabled();
  });

  it("offers no way to open, take or resolve a case to a reader", async () => {
    await renderAt("/assets/integrity", reader);

    expect(await screen.findByRole("table", { name: "Integrity flags" })).toBeInTheDocument();
    expect(await screen.findByText(/CAM-2 burnt/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Open a case" })).not.toBeInTheDocument();
  });

  it.each(["fr", "en", "ar", "emk", "nqo"] as const)("has no serious accessibility violation on a case (%s)", async (language) => {
    const { i18n } = await renderAt("/assets/integrity", handler, language);

    fireEvent.click(await screen.findByRole("button", { name: i18n.t("portal.integrity.case.create") }));
    await screen.findByRole("button", { name: i18n.t("portal.integrity.case.resolve.action") });

    expect((await axe.run(document.body, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });
});
