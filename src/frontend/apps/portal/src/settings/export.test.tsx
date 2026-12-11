import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen } from "@testing-library/react";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi } from "../testing/fakeApi";
import { seriousViolations, untranslatedTexts } from "../testing/localization";
import { findTable } from "../testing/tables";

const admin = ["tenancy.export.request"];
const ready = {
  id: "0192f0c1-0000-7000-8000-00000000e001", status: "ready", requestedAt: "2026-12-10T08:00:00Z", expiresAt: "2026-12-17T08:05:00Z", size: 2048,
};

async function open(api: ReturnType<typeof fakeApi>, pseudo = false) {
  const i18n = await createI18n({ language: "en", pseudo });
  render(<App i18n={i18n} auth={await signedInAuth()} api={api.client} history={createMemoryHistory({ initialEntries: ["/settings/export"] })} />);
}

describe("company data export (US-P3-OPS-04)", () => {
  it("asks for a copy, then waits for it", async () => {
    const api = fakeApi({ permissions: admin });
    await open(api);

    fireEvent.click(await screen.findByRole("button", { name: "Prepare a copy" }));

    expect(await screen.findByText("Being prepared")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Prepare a copy" })).toBeDisabled();
    expect(api.sent.map((call) => `${call.method} ${call.path}`)).toContain("POST /api/v1/tenancy/exports");
  });

  it("offers a ready copy for download until it expires", async () => {
    await open(fakeApi({ permissions: admin, exports: [ready, { ...ready, id: "old", status: "expired" }] }));
    await findTable("Download your data");

    expect(screen.getAllByRole("button", { name: /Download the copy asked on/u })).toHaveLength(1);
    expect(screen.getByText("Expired")).toBeInTheDocument();
    expect(await seriousViolations()).toEqual([]);
  });

  it("is only for administrators", async () => {
    await open(fakeApi({ permissions: [] }));

    expect(await screen.findByText("You cannot download the company's data")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Prepare a copy" })).not.toBeInTheDocument();
  });

  it("is written in the reader's language", async () => {
    await open(fakeApi({ permissions: admin, exports: [ready] }), true);
    await screen.findByRole("table");

    expect(untranslatedTexts({})).toEqual([]);
  });
});
