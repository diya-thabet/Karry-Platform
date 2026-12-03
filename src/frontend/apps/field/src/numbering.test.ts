import "fake-indexeddb/auto";
import { generateDeviceKey, importPinKey, publicJwk } from "@karry/crypto";
import { openOfflineDb, type DeviceRecord, type KarryOfflineDb } from "@karry/offline";
import { deskNumberingPath, numberBlocksPath, refreshNumbering } from "./numbering";

interface Sent { method: string; url: string; idempotencyKey: string | null }

/** A desk (or a field tablet) and a server answering each request in turn. */
async function tablet(role: DeviceRecord["role"], answers: { status: number; body?: unknown }[]) {
  const db = openOfflineDb(`numbering-${crypto.randomUUID()}`);
  const keys = await generateDeviceKey();
  await db.device.put({
    id: "this", deviceId: "0197abcd-1234-7000-8000-0000000000d1", tenantId: "t1", siteId: "s1", privateKey: keys.privateKey,
    publicKey: await publicJwk(keys.publicKey), pinKey: await importPinKey(new Uint8Array(32)), enrolledAt: "2026-12-01T10:00:00Z", clockOffsetMs: 0,
    ...(role ? { role } : {}),
  });
  const sent: Sent[] = [];
  // Like the browser's fetch: called on another object (`call.send(...)`), it throws "Illegal invocation".
  const send = vi.fn(function fetchLike(this: unknown, url: string | URL | Request, init?: RequestInit) {
    if (this !== undefined && this !== globalThis) {
      throw new TypeError("Illegal invocation");
    }

    const headers = new Headers(init?.headers);
    sent.push({ method: init?.method ?? "GET", url: url instanceof Request ? url.url : url.toString(), idempotencyKey: headers.get("Idempotency-Key") });
    const answer = answers.shift();
    return answer ? Promise.resolve(new Response(JSON.stringify(answer.body ?? {}), { status: answer.status })) : Promise.reject(new TypeError("Failed to fetch"));
  }) as unknown as typeof fetch;
  return { db, sent, send };
}

const open = (id: string, first: number, last: number, next: number) => ({ id, first, last, next, status: "open" });
const kept = async (db: KarryOfflineDb) => db.numbering.get("this");
const at = () => new Date("2026-12-03T07:00:00Z");

describe("refreshing the desk's numbering (ADR-0043, ADR-0045 §11)", () => {
  it("keeps the policy, the stored-tare setting and the open blocks, with numbers enough", async () => {
    const { db, sent, send } = await tablet("weighbridge", [{ status: 200, body: { policy: "provisional_allowed", storedTareAllowed: true, blocks: [open("b1", 101, 150, 120)] } }]);

    expect(await refreshNumbering(db, send, at)).toBe("ok");

    expect(sent.map((s) => `${s.method} ${s.url}`)).toEqual([`GET ${deskNumberingPath}`]);
    expect(await kept(db)).toEqual({
      id: "this", policy: "provisional_allowed", storedTareAllowed: true, blocks: [{ id: "b1", first: 101, last: 150, next: 120 }], provisionalNext: 1,
      refreshedAt: "2026-12-03T07:00:00.000Z",
    });
  });

  it("reserves a block, once per request, when fewer than 10 numbers are left", async () => {
    const { db, sent, send } = await tablet("weighbridge", [
      { status: 200, body: { policy: "online_only", storedTareAllowed: false, blocks: [open("b1", 101, 110, 105)] } },
      { status: 201, body: open("b2", 111, 160, 111) },
      { status: 200, body: { policy: "online_only", storedTareAllowed: false, blocks: [open("b1", 101, 110, 105), open("b2", 111, 160, 111)] } },
    ]);

    expect(await refreshNumbering(db, send, at)).toBe("ok");

    expect(sent.map((s) => `${s.method} ${s.url}`)).toEqual([`GET ${deskNumberingPath}`, `POST ${numberBlocksPath}`, `GET ${deskNumberingPath}`]);
    expect(sent[1]?.idempotencyKey).toMatch(/^[0-9a-f-]{36}$/);
    expect((await kept(db))?.blocks.map((b) => b.id)).toEqual(["b1", "b2"]);
  });

  it("keeps the policy it read when the reservation fails on the network (TC-P3-WB-006)", async () => {
    // The second request (the reservation) finds no answer: the network fails, as for a desk that ran out offline.
    const { db, sent, send } = await tablet("weighbridge", [{ status: 200, body: { policy: "provisional_allowed", storedTareAllowed: false, blocks: [] } }]);

    expect(await refreshNumbering(db, send, at)).toBe("ok");

    expect(sent.map((s) => `${s.method} ${s.url}`)).toEqual([`GET ${deskNumberingPath}`, `POST ${numberBlocksPath}`]);
    expect(await kept(db)).toMatchObject({ policy: "provisional_allowed", blocks: [] });
  });

  it("keeps the numbers it gave while offline above the server's", async () => {
    const { db, send } = await tablet("weighbridge", [{ status: 200, body: { policy: "online_only", storedTareAllowed: false, blocks: [open("b1", 101, 150, 101)] } }]);
    await db.numbering.put({ id: "this", policy: "online_only", storedTareAllowed: false, blocks: [{ id: "b1", first: 101, last: 150, next: 104 }], provisionalNext: 5, refreshedAt: "x" });

    await refreshNumbering(db, send, at);

    expect(await kept(db)).toMatchObject({ blocks: [{ id: "b1", next: 104 }], provisionalNext: 5 });
  });

  it("keeps what it has when offline or refused", async () => {
    const offline = await tablet("weighbridge", []);
    const refused = await tablet("weighbridge", [{ status: 401 }]);

    expect(await refreshNumbering(offline.db, offline.send, at)).toBe("failed");
    expect(await refreshNumbering(refused.db, refused.send, at)).toBe("failed");
    expect(await kept(offline.db)).toBeUndefined();
  });

  it.each([undefined, "field"] as const)("does nothing on a field tablet (role %s)", async (role) => {
    const { db, sent, send } = await tablet(role, []);

    expect(await refreshNumbering(db, send, at)).toBe("skipped");
    expect(sent).toEqual([]);
  });
});
