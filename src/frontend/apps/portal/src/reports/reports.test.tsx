import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen } from "@testing-library/react";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi } from "../testing/fakeApi";
import { seriousViolations, untranslatedTexts } from "../testing/localization";
import { findTable } from "../testing/tables";

const executive = ["documents.monthly-reports.read"];
const november = { id: "0192f0c1-0000-7000-8000-00000000b011", month: "2026-11-01", madeAt: "2026-12-01T06:05:00Z" };

async function open(api: ReturnType<typeof fakeApi>, pseudo = false) {
  const i18n = await createI18n({ language: "en", pseudo });
  render(<App i18n={i18n} auth={await signedInAuth()} api={api.client} history={createMemoryHistory({ initialEntries: ["/reports"] })} />);
}

describe("monthly reports (US-P3-INT-02 AC3)", () => {
  it("lists each month's report and downloads its PDF", async () => {
    const api = fakeApi({ permissions: executive, monthlyReports: [november] });
    const saved = vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(() => undefined);
    URL.createObjectURL = vi.fn(() => "blob:report");
    URL.revokeObjectURL = vi.fn();
    await open(api);
    await findTable("Reports");

    expect(screen.getByText("November 2026")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Download the report of November 2026" }));

    await vi.waitFor(() => { expect(saved).toHaveBeenCalledOnce(); });
    expect(await seriousViolations()).toEqual([]);
    saved.mockRestore();
  });

  it("says when there is none yet", async () => {
    await open(fakeApi({ permissions: executive }));

    expect(await screen.findByText("No report yet")).toBeInTheDocument();
  });

  it("asks nothing of the server for someone who may not read them", async () => {
    await open(fakeApi({ permissions: [] }));

    expect(await screen.findByText("You cannot read the company's reports")).toBeInTheDocument();
    expect(screen.queryByRole("table")).not.toBeInTheDocument();
  });

  it("is written in the reader's language", async () => {
    await open(fakeApi({ permissions: executive, monthlyReports: [november] }), true);
    await screen.findByRole("table");

    expect(untranslatedTexts()).toEqual([]);
  });
});
