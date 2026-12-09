import "fake-indexeddb/auto";
import { generateDeviceKey, importPinKey, pinVerifier, publicJwk, toBase64 } from "@karry/crypto";
import { openOfflineDb, type KarryOfflineDb } from "@karry/offline";
import { unlockReceiver } from "./fuelReceiver";
import { failuresBeforeLock, type Session } from "./unlock";

const attendantRow = { id: "0192f0a1-0000-7000-8000-0000000000e1", employeeId: "POMPISTE-1", name: "Pompiste" };
const receiverRow = { id: "0192f0a1-0000-7000-8000-0000000000e2", employeeId: "CONDUCTEUR-7", name: "Conducteur" };
const attendantPin = "804613";
const receiverPin = "135790";
const attendant: Session = { userId: attendantRow.id, name: attendantRow.name, employeeId: attendantRow.employeeId, checkedBy: "tablet" };
const offline = vi.fn(() => Promise.reject(new TypeError("Failed to fetch"))) as unknown as typeof fetch;

/** A tablet that unlocked both people online an hour ago and is offline now. */
async function tablet(): Promise<KarryOfflineDb> {
  const db = openOfflineDb(`receiver-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  const pinKey = await importPinKey(new Uint8Array(32).fill(3));
  await db.device.put({
    id: "this", deviceId: "0192f0a1-0000-7000-8000-0000000000d1", tenantId: "t1", siteId: "s1", privateKey: keys.privateKey,
    publicKey: await publicJwk(keys.publicKey), pinKey, enrolledAt: "2026-10-28T10:00:00Z", clockOffsetMs: 0,
  });
  await db.settings.put({ id: "this", autoLockMinutes: 5, offlineSessionHours: 72 });
  const salt = toBase64(new Uint8Array(16).fill(9));
  for (const [row, pin] of [[attendantRow, attendantPin], [receiverRow, receiverPin]] as const) {
    await db.users.put({ ...row, pin: { salt, iterations: 1000, verifier: await pinVerifier(pinKey, pin, salt, 1000) } });
    await db.unlocks.put({ userId: row.id, lastOnlineAt: new Date(Date.now() - 3_600_000).toISOString(), failures: 0, lockedUntil: null });
  }

  return db;
}

describe("the receiver's unlock on the attendant's tablet (ADR-0052)", () => {
  it("accepts the receiver's own PIN and leaves the attendant's record as it was", async () => {
    const db = await tablet();
    const before = await db.unlocks.get(attendantRow.id);

    expect(await unlockReceiver(db, attendant, { employeeId: "CONDUCTEUR-7", pin: receiverPin }, offline)).toEqual({ userId: receiverRow.id, name: receiverRow.name, employeeId: "CONDUCTEUR-7", checkedBy: "tablet" });
    expect(await db.unlocks.get(attendantRow.id)).toEqual(before);
  });

  it("counts a wrong PIN against the receiver only, and locks the receiver, not the attendant", async () => {
    const db = await tablet();

    for (let attempt = 1; attempt < failuresBeforeLock; attempt++) {
      expect(await unlockReceiver(db, attendant, { employeeId: "CONDUCTEUR-7", pin: "000000" }, offline)).toBe("wrong");
    }

    expect(await unlockReceiver(db, attendant, { employeeId: "CONDUCTEUR-7", pin: "000000" }, offline)).toBe("locked");
    expect((await db.unlocks.get(attendantRow.id))?.failures).toBe(0);
  });

  it("refuses the attendant as the receiver, whatever the case, before any request", async () => {
    const db = await tablet();
    const send = vi.fn() as unknown as typeof fetch;

    expect(await unlockReceiver(db, attendant, { employeeId: " pompiste-1 ", pin: attendantPin }, send)).toBe("same_person");
    expect(send).not.toHaveBeenCalled();
    expect((await db.unlocks.get(attendantRow.id))?.failures).toBe(0);
  });

  it("refuses a person who turns out to be the attendant under another ID", async () => {
    const db = await tablet();
    await db.users.put({ ...attendantRow, employeeId: "POMPISTE-ALIAS", pin: (await db.users.get(attendantRow.id))?.pin ?? null });
    const alias = { ...attendantRow, employeeId: "POMPISTE-ALIAS" };

    expect(await unlockReceiver(db, attendant, { employeeId: alias.employeeId, pin: attendantPin }, offline)).toBe("same_person");
  });

  it("passes on the tablet's own reasons: unknown here needs the network", async () => {
    const db = await tablet();

    expect(await unlockReceiver(db, attendant, { employeeId: "UNKNOWN", pin: "123456" }, offline)).toBe("online");
  });
});
