import { deviceAssertion } from "@karry/crypto";
import { applyChanges, applySubmissions, collectionsOf, type ChangeSet, type DeviceRecord, type KarryOfflineDb, type SubmissionRow } from "@karry/offline";

export const changesPath = "/api/v1/sync/changes";

/** How often the home screen refreshes the reference data while it is open (and at once when the network returns). */
export const refreshEveryMs = 5 * 60 * 1000;

/**
 * When to refresh next. Each tablet draws its own moment within 30 seconds either side of the five minutes, so the
 * tablets of a site that all opened at the start of the shift do not ask at the same second ever after. After a 429
 * or a 503 the tablet waits longer than any `Retry-After` the API sends (60 s at most), plus up to 30 s of its own.
 */
export function nextRefreshMs(outcome: PullOutcome, random: () => number = Math.random): number {
  return outcome === "busy" ? 60_000 + random() * 30_000 : refreshEveryMs - 30_000 + random() * 60_000;
}

/** A full snapshot at least this often, even when deltas succeed (ADR-0028 §5). */
export const snapshotEveryMs = 24 * 60 * 60 * 1000;

/** How a refresh of the reference data ended. `busy`: the server asked the tablet to wait (429, threat T-12; or 503). */
export type PullOutcome = "ok" | "offline" | "revoked" | "failed" | "busy";

/**
 * A request signed by the tablet (ADR-0028 §3), dated by the server's clock as far as the tablet knows it. When the
 * server says the clock is wrong it sends its time: the offset is corrected and kept, and the request is sent once more.
 */
export async function deviceFetch(db: KarryOfflineDb, device: DeviceRecord, method: string, url: string, send: typeof fetch = fetch, body?: unknown): Promise<Response> {
  let offset = device.clockOffsetMs;
  for (let attempt = 0; ; attempt++) {
    const authorization = await deviceAssertion(device.privateKey, {
      deviceId: device.deviceId, tenantId: device.tenantId, method, path: url.split("?")[0] ?? url, now: Date.now() + offset,
    });
    const headers: Record<string, string> = { Authorization: `Device ${authorization}` };
    if (body !== undefined) {
      headers["Content-Type"] = "application/json";
    }

    const response = await send(url, { method, headers, ...(body === undefined ? {} : { body: JSON.stringify(body) }) });
    const serverTime = attempt === 0 && response.status === 401 ? await clockSkew(response.clone()) : null;
    if (serverTime === null) {
      return response;
    }

    offset = Date.parse(serverTime) - Date.now();
    device.clockOffsetMs = offset;
    await db.device.update("this", { clockOffsetMs: offset });
  }
}

/**
 * Refreshes the reference data of the tablet's site (US-P1-OFF-03): a delta from the last cursor, or a full snapshot
 * when there is none, the last one is a day old, or the server no longer accepts the cursor. The answer is applied in
 * one IndexedDB transaction.
 */
export async function pullChanges(db: KarryOfflineDb, send: typeof fetch = fetch): Promise<PullOutcome> {
  const device = await db.device.get("this");
  if (!device) {
    return "failed";
  }

  try {
    let response = await deviceFetch(db, device, "GET", await changesUrl(db, device), send);
    if (response.status === 422 || response.status === 400) {
      // sync.cursor_expired or sync.cursor_invalid: start again from a snapshot.
      response = await deviceFetch(db, device, "GET", changesPath, send);
    }

    if (response.status === 401 && (await problemCode(response.clone())) === "devices.revoked") {
      return "revoked";
    }

    // 429: too many requests (T-12); 503: a service of the API is down for a moment (H-R1, H-R4). Both say "come back".
    if (response.status === 429 || response.status === 503) {
      return "busy";
    }

    if (!response.ok) {
      return "failed";
    }

    const set = (await response.json()) as ChangeSet & { changes: { submissions?: { upserts: SubmissionRow[] } } };
    await applyChanges(db, set);
    // What became of the commands this tablet sent (ADR-0031 §8): final statuses of those answered "waiting".
    const submissions = set.changes.submissions?.upserts ?? [];
    if (submissions.length > 0) {
      await applySubmissions(db, submissions, new Date(set.serverTime));
    }

    return "ok";
  } catch (error) {
    return error instanceof TypeError ? "offline" : "failed";
  }
}

/** The cursor to continue from, unless a snapshot is due. */
async function changesUrl(db: KarryOfflineDb, device: DeviceRecord): Promise<string> {
  const wanted = collectionsOf(device.role);
  const states = (await db.syncState.toArray()).filter((s) => wanted.includes(s.collection));
  const serverNow = Date.now() + device.clockOffsetMs;
  const cursor = states[0]?.cursor ?? null;
  const lastFull = states.map((s) => s.lastFullAt).filter((t): t is string => t !== null).sort()[0];
  const complete = states.length === wanted.length && states.every((s) => s.cursor === cursor);
  const fresh = lastFull !== undefined && serverNow - Date.parse(lastFull) < snapshotEveryMs;
  return cursor !== null && complete && fresh ? `${changesPath}?cursor=${encodeURIComponent(cursor)}` : changesPath;
}

async function clockSkew(response: Response): Promise<string | null> {
  try {
    const problem = (await response.json()) as { code?: string; serverTime?: string };
    return problem.code === "devices.clock_skew" && typeof problem.serverTime === "string" ? problem.serverTime : null;
  } catch {
    return null;
  }
}

async function problemCode(response: Response): Promise<string | null> {
  try {
    return ((await response.json()) as { code?: string }).code ?? null;
  } catch {
    return null;
  }
}
