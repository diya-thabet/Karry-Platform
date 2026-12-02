import "fake-indexeddb/auto";
import { openOfflineDb, type DeskNumberingRecord } from "@karry/offline";
import { mergedBlocks, nextNumber, numbersLeft, provisionalNumber, takeNumber } from "./numberingRules";

const desk = "0197abcd-1234-7000-8000-0000000000d1";

const numbering = (overrides: Partial<DeskNumberingRecord> = {}): DeskNumberingRecord => ({
  id: "this", policy: "online_only", storedTareAllowed: false, provisionalNext: 1, refreshedAt: "2026-12-03T07:00:00Z",
  blocks: [{ id: "b1", first: 101, last: 103, next: 102 }, { id: "b2", first: 151, last: 200, next: 151 }], ...overrides,
});

describe("the desk's ticket numbers (ADR-0043, ADR-0045 §11)", () => {
  it("gives its oldest block's next number, then the next block's", () => {
    expect(nextNumber(numbering(), desk)).toEqual({ number: 102 });
    expect(nextNumber(numbering({ blocks: [{ id: "b1", first: 101, last: 103, next: 104 }, { id: "b2", first: 151, last: 200, next: 151 }] }), desk)).toEqual({ number: 151 });
  });

  it("with no number left, gives a provisional number only where the company allows it", () => {
    const used = { blocks: [{ id: "b1", first: 101, last: 103, next: 104 }] };

    expect(nextNumber(numbering(used), desk)).toBeNull();
    expect(nextNumber(numbering({ ...used, policy: "provisional_allowed", provisionalNext: 7 }), desk)).toEqual({ provisionalNumber: "P-0197ABCD-7" });
    expect(nextNumber(undefined, desk)).toBeNull();
  });

  it("writes a provisional number as the server does: the desk's first 8 hex digits, then its sequence", () => {
    expect(provisionalNumber(desk, 1)).toBe("P-0197ABCD-1");
  });

  it("keeps the later next number of the server's and its own, and drops the blocks the server no longer lists", () => {
    const merged = mergedBlocks(
      [{ id: "b1", first: 101, last: 103, next: 103 }, { id: "gone", first: 1, last: 50, next: 10 }],
      [
        { id: "b2", first: 151, last: 200, next: 151, status: "open" },
        { id: "b1", first: 101, last: 103, next: 102, status: "open" },
        { id: "void", first: 201, last: 250, next: 201, status: "voided" },
      ],
    );

    expect(merged).toEqual([{ id: "b1", first: 101, last: 103, next: 103 }, { id: "b2", first: 151, last: 200, next: 151 }]);
    expect(numbersLeft(merged)).toBe(51);
  });

  it("takes a number once: the same number a second time is refused, the next one is not", async () => {
    const db = openOfflineDb(`numbers-${crypto.randomUUID()}`);
    await db.numbering.put(numbering());

    expect(await takeNumber(db, desk, { number: 102 })).toBe(true);
    expect(await takeNumber(db, desk, { number: 102 })).toBe(false);
    expect(await takeNumber(db, desk, { number: 103 })).toBe(true);
    expect(nextNumber(await db.numbering.get("this"), desk)).toEqual({ number: 151 });
  });

  it("moves the provisional sequence on when it takes a provisional number", async () => {
    const db = openOfflineDb(`numbers-${crypto.randomUUID()}`);
    await db.numbering.put(numbering({ policy: "provisional_allowed", blocks: [], provisionalNext: 3 }));

    expect(await takeNumber(db, desk, { number: 3 })).toBe(false);
    expect(await takeNumber(db, desk, { provisionalNumber: "P-0197ABCD-3" })).toBe(true);
    expect(nextNumber(await db.numbering.get("this"), desk)).toEqual({ provisionalNumber: "P-0197ABCD-4" });
  });
});
