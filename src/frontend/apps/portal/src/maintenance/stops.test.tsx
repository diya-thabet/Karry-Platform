import { createMemoryHistory } from "@tanstack/react-router";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import axe from "axe-core";
import { signedInAuth } from "@karry/auth/testing";
import { createI18n } from "@karry/i18n";
import { App } from "../App";
import { fakeApi } from "../testing/fakeApi";

const read = ["maintenance.installations.read"];
const stop = {
  assetId: "0192f0c1-0000-7000-8000-00000000a001", assetCode: "PEL-01", siteId: "0192f0c1-0000-7000-8000-00000000b001",
  date: "2027-01-10", stopsSaved: 1, knownMinutes: 120, itemsOfUnknownDuration: 1,
  items: [
    { kind: "task", id: "0192f0c1-0000-7000-8000-00000000c001", name: "Grease", dueDate: "2027-01-10", daysEarly: 0, sacrificedPercent: 0, minutes: 120, workOrderId: null },
    { kind: "part", id: "0192f0c1-0000-7000-8000-00000000c002", name: "Jaw plate · left", dueDate: "2027-01-13", daysEarly: 3, sacrificedPercent: 6.3, minutes: null, workOrderId: null },
  ],
};

async function renderStops(permissions: string[]) {
  const api = fakeApi({ permissions, stops: [stop], notPlaced: [{ assetId: stop.assetId, assetCode: "PEL-01", kind: "part", id: "0192f0c1-0000-7000-8000-00000000c003", name: "Belt", why: "no_reading" }] });
  const i18n = await createI18n({ language: "en", pseudo: false });
  const auth = await signedInAuth({ stepUp: true });
  const view = render(<App i18n={i18n} auth={auth} api={api.client} history={createMemoryHistory({ initialEntries: ["/maintenance/stops"] })} />);
  return { api, ...view };
}

describe("grouped stops (US-P4-MNT-14)", () => {
  it("shows what a stop does, saves and gives up, and what has no date", async () => {
    const { container } = await renderStops(read);

    const card = await screen.findByRole("region", { name: /^PEL-01/ });

    expect(within(card).getByRole("row", { name: /Jaw plate/ })).toHaveTextContent("6.3 %");
    expect(screen.getByText("PEL-01 · Belt", { exact: false })).toHaveTextContent("no meter reading to count from");
    expect(within(card).queryByRole("button")).not.toBeInTheDocument();
    expect((await axe.run(container, { rules: { "color-contrast": { enabled: false } } })).violations).toEqual([]);
  });

  it("sends the planner's version: what is kept, the day and who works", async () => {
    const { api } = await renderStops([...read, "maintenance.workorders.read", "maintenance.workorders.manage"]);
    fireEvent.click(await screen.findByRole("button", { name: "Plan this stop" }));
    const dialog = await screen.findByRole("dialog");
    const confirm = within(dialog).getByRole("button", { name: "Schedule the work" });
    expect(confirm).toBeDisabled();

    fireEvent.click(within(dialog).getByRole("checkbox", { name: "Jaw plate · left" }));
    fireEvent.click(await within(dialog).findByRole("checkbox", { name: "Sami Ben Ali" }));
    fireEvent.change(within(dialog).getByLabelText("Day"), { target: { value: "2027-01-11" } });
    expect(confirm).toBeDisabled();
    fireEvent.change(within(dialog).getByLabelText("Day"), { target: { value: "2027-01-09" } });
    fireEvent.click(confirm);

    await waitFor(() => {
      expect(api.sent.find((call) => call.method === "POST")?.body).toMatchObject({ assetId: stop.assetId, plan: { mechanics: ["mech-1"] }, items: [{ kind: "task", id: stop.items[0]?.id }] });
    });
    expect(await screen.findByText("No stop to group for now.")).toBeInTheDocument();
  });
});
