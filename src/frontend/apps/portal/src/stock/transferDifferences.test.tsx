import { fireEvent, screen, within } from "@testing-library/react";
import { bins, choose, clean, fill, prepared, press, renderAt, road, stores, world } from "./transferWorld";
import type { Transfer } from "./transferApi";

const [mayReceive, maySettle] = ["inventory.stock.receive", "inventory.transfers.settle"];
const { central, north } = stores;
const line = road.lines[0];
if (!line) {
  throw new Error("The transfer of these tests has a line.");
}

const page = `transfers/${road.id}` as const;
const oil = { ...line, itemCode: "HUILE", unit: "l", quantity: 20, serials: [] };
const ofOil: Transfer = { ...road, lines: [oil] };
const disputed: Transfer = { ...ofOil, status: "disputed", receivedAt: "2026-12-24T09:00:00Z", lines: [{ ...oil, damaged: 1, missing: 4, open: 5 }] };
const lost: Transfer = { ...road, status: "disputed", receivedAt: "2026-12-24T09:00:00Z", lines: [{ ...line, damaged: 1, missing: 1, open: 2, openSerials: ["S-1", "S-2"] }] };
const button = (name: string) => screen.getByRole("button", { name });

describe("what arrives is not what was sent (US-P5-INV-10, ADR-0060)", () => {
  it("receives what is good, and says how much is damaged, missing or extra", async () => {
    const api = world([mayReceive], { transfers: [ofOil] });
    const { container } = await renderAt(north, page, api);
    fireEvent.click(await screen.findByRole("checkbox", { name: "Something is missing, damaged or extra" }));
    fill(/^Damaged on line 1/, "1");
    fill(/^Missing on line 1/, "25");
    await choose(/^Bin of line 1/, /B-02/);
    expect(button("Receive the goods")).toBeDisabled();
    fill(/^Missing on line 1/, "3,5");
    await press("Add an extra item");
    fill(/^Extra item 1/, " Courroie ");
    fill(/^Quantity of extra item 1/, "2");
    await clean(container);
    await press("Receive the goods");

    expect(await screen.findByText("Differences to settle")).toBeInTheDocument();
    expect(screen.getByText("Courroie: 2")).toBeInTheDocument();
    expect(screen.getByText(/1 damaged, 3\.5 missing, 4\.5 to settle/)).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([
      { lines: [{ line: 0, binId: bins.b2.id, damaged: "1", missing: "3.5" }], extra: [{ what: "Courroie", quantity: "2" }] },
    ]);
  });

  it("names the pieces, and asks no bin when none of them is good", async () => {
    const api = world([mayReceive]);
    await renderAt(north, page, api);
    fireEvent.click(await screen.findByRole("checkbox", { name: "Something is missing, damaged or extra" }));
    await choose(/^Piece S-1/, /^Missing$/);
    expect(button("Receive the goods")).toBeDisabled();
    await choose(/^Piece S-2/, /^Damaged$/);
    await press("Receive the goods");
    expect(await screen.findByText("Differences to settle")).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([
      { lines: [{ line: 0, binId: null, damaged: "1", missing: "1", damagedSerials: ["S-2"], missingSerials: ["S-1"] }], extra: [] },
    ]);
  });

  it("settles a part into the store it goes to, then writes off the rest", async () => {
    const api = world([maySettle], { transfers: [structuredClone(disputed)] });
    const { container } = await renderAt(north, page, api);
    await choose(/^What became of line 1/, /^Arrived after all/);
    fill(/^Quantity of line 1/, "2");
    fill(/^Reason for line 1/, "Second camion");
    expect(button("Settle")).toBeDisabled();
    await choose(/^Bin of line 1/, /B-01/);
    await clean(container);
    await press("Settle");
    expect(await screen.findByText(/3 to settle/)).toBeInTheDocument();

    await choose(/^What became of line 1/, /^Lost or worthless/);
    fill(/^Reason for line 1/, "Cassé");
    await press("Settle");
    expect(await screen.findByText("Received")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Settled differences" })).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([
      { line: 0, outcome: "arrived", quantity: "2", serials: null, binId: bins.b1.id, reason: "Second camion" },
      { line: 0, outcome: "written-off", quantity: "3", serials: null, binId: null, reason: "Cassé" },
    ]);
  });

  it("settles chosen pieces back into the store that sent them", async () => {
    const api = world([maySettle], { transfers: [structuredClone(lost)] });
    await renderAt(central, page, api);
    fireEvent.click(await screen.findByRole("combobox", { name: /^What became of line 1/ }));
    expect((await screen.findAllByRole("option")).map((one) => one.textContent)).toEqual(["Came back to the store that sent it", "Lost or worthless: written off"]);
    fireEvent.click(screen.getByRole("option", { name: /^Came back/ }));
    fireEvent.click(screen.getByRole("checkbox", { name: "S-2" }));
    await choose(/^Bin of line 1/, /A-01/);
    fill(/^Reason for line 1/, "Resté");
    await press("Settle");
    expect(await screen.findByText(/1 to settle/)).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([{ line: 0, outcome: "returned", quantity: "1", serials: ["S-1"], binId: bins.a1.id, reason: "Resté" }]);
  });

  it("closes the extra items with a reason", async () => {
    const api = world([maySettle], { transfers: [{ ...ofOil, status: "disputed", extra: [{ what: "Courroie", quantity: 2 }] }] });
    await renderAt(north, page, api);
    await press("Close the extra items");
    fill(/^What became of the extra items/, "Rendu au chauffeur");
    await press("Close them");
    expect(await screen.findByText("Extra items closed")).toBeInTheDocument();
    expect(api.writes().map((call) => call.body)).toEqual([{ line: null, outcome: "extra-closed", quantity: 0, serials: null, binId: null, reason: "Rendu au chauffeur" }]);
  });

  it("offers settling only to those who may, and only while something is open", async () => {
    for (const [transfer, permissions] of [[disputed, [mayReceive]], [prepared, [maySettle]]] as const) {
      const shown = await renderAt(north, page, world([...permissions], { transfers: [transfer] }));
      const main = await screen.findByRole("heading", { name: "Transfer TR-2026-0007" });
      expect(within(main.ownerDocument.body).queryByRole("heading", { name: "Differences to settle" })).not.toBeInTheDocument();
      shown.unmount();
    }
  });
});
