// P2.12a burst (sub-phases §P2.12a, M2 exit gate): the shift change at one site. Each tablet, enrolled in setup by a
// site manager, pulls its site, then sends what a shift change leaves on it: 5 shift entries started and ended
// (10 commands, each signed as the app signs it: RFC 8785 record hash, envelope signed by the tablet's key, the command
// signed again), with a ~200 KB photo per command and the operator's handwritten signature (strokes and image), all
// uploaded by pre-signed PUT before the batches that cite them.
// Setup registers one machine with an hour meter per tablet (two tablets on one meter at once are a conflict).
// Pass: no 5xx and no failed request, every command stored at once (accepted, or kept with its integrity flags;
// never waiting, refused or duplicated), p95 batch
// < 1 s (a latency gate, reported only on shared runners). The queue gate (outboxes drained within 10 s of the end)
// is tests/load/outbox-drained.sh, run after this by tests/load/run.sh.
// Docs: docs/05-quality/load-testing.md. Signing code: crypto.gen.js, the bundle of @karry/crypto (the app's own).
import "./lib/k6-shims.js";
import http from "k6/http";
import { check, fail, sleep } from "k6";
import { Counter, Trend } from "k6/metrics";
import { canonicalize, handwrittenHashes, payloadHash, sha256Bytes, signEnvelope, sign, toBase64Url } from "./lib/crypto.gen.js";
import { api, bearer, deviceAuthorization, enrolTablet, latencyGate, newTabletKey, signIn, tabletKey } from "./lib/karry.js";

const tablets = Number(__ENV.BURST_TABLETS ?? 300);
const entries = Number(__ENV.BURST_ENTRIES ?? 5); // started and ended: two commands each
const perBatch = Number(__ENV.BURST_BATCH ?? 5);
const arrivalSeconds = Number(__ENV.BURST_ARRIVAL_SECONDS ?? 120); // the tablets come back over two minutes
const photoBytes = Number(__ENV.BURST_PHOTO_BYTES ?? 200 * 1024);
const company = __ENV.KARRY_COMPANY ?? "demo-carriere-a";
const manager = `site-manager@${company}.karry.test`;
const commands = tablets * entries * 2;

const accepted = new Counter("commands_stored"); // accepted, or stored with the flags it raised ("conflict")
const flagged = new Counter("flags_raised");
const notAccepted = new Counter("commands_not_accepted");
const serverErrors = new Counter("server_errors");
const uploaded = new Counter("blobs_uploaded");
const batchDuration = new Trend("batch_duration", true);

export const options = {
  setupTimeout: "15m",
  teardownTimeout: "10m",
  scenarios: {
    shift_change: { executor: "per-vu-iterations", vus: tablets, iterations: 1, maxDuration: "15m", exec: "shiftChange" },
  },
  thresholds: {
    http_req_failed: ["rate==0"],
    server_errors: ["count==0"],
    commands_stored: [`count==${commands}`],
    commands_not_accepted: ["count==0"],
    blobs_uploaded: [`count==${commands * 3}`],
    batch_duration: latencyGate("p(95)<1000"),
    checks: ["rate==1"],
  },
};

/** The site manager's session, signed in again shortly before it expires (setup outlasts a token). */
function managerSession() {
  let person = signIn(manager, company);
  return () => {
    if (Date.now() > person.expiresAt - 30_000) person = signIn(manager, company);
    return { headers: { ...bearer(person).headers, "Content-Type": "application/json" } };
  };
}

/** Each tablet enrolled by the site manager, with a key of its own. */
async function enrolTablets(session, site) {
  const enrolled = [];
  for (let i = 0; i < tablets; i++) {
    const created = http.post(`${api}/api/v1/identity/devices/enrollments`, JSON.stringify({ siteId: site }), session());
    check(created, { "enrolment code 201": (r) => r.status === 201 }) || fail(`enrolment code ${i}: ${created.status} ${created.body}`);
    enrolled.push(await enrolTablet(company, created.json().code, await newTabletKey(), i));
  }

  return enrolled;
}

/**
 * One machine with its hour meter per tablet, as at a real shift change (two tablets on one meter at once are a
 * conflict by design). Codes are new on every run.
 */
function registerMachines(session, site) {
  const run = Date.now().toString(36).slice(-5).toUpperCase();
  const machines = [];
  for (let i = 0; i < tablets; i++) {
    const code = `LD${run}-${i}`;
    const registered = http.post(`${api}/api/v1/assets`, JSON.stringify({
      code, name: `Charge ${i}`, type: "excavator", make: null, model: null, serialNumber: null, plate: null, year: null, acquiredOn: null,
      siteId: site, meters: [{ kind: "hours", initialReading: firstReading(i), installedOn: null }],
    }), session());
    check(registered, { "machine 201": (r) => r.status === 201 }) || fail(`machine ${i}: ${registered.status} ${registered.body}`);
    machines.push(code);
  }

  return machines;
}

/** The hour meter of the i-th machine starts here. */
const firstReading = (i) => 100000 + i * 1000;

export async function setup() {
  const session = managerSession();
  const site = http.get(`${api}/api/v1/organization/sites`, session()).json().items[0].id;
  const enrolled = await enrolTablets(session, site);
  return { site, tablets: enrolled, machines: registerMachines(session, site) };
}

/** A UUIDv7 (RFC 9562), lowercase, as the app makes them (@karry/offline uuidv7). */
function uuidv7() {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  let ms = Date.now();
  for (let i = 5; i >= 0; i--) {
    bytes[i] = ms % 256;
    ms = Math.floor(ms / 256);
  }

  bytes[6] = 0x70 | (bytes[6] & 0x0f);
  bytes[8] = 0x80 | (bytes[8] & 0x3f);
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/** Unique bytes standing for a photo (the server checks the declared type and the hash, not the pixels). */
function photo() {
  const bytes = new Uint8Array(photoBytes);
  for (let at = 0; at < bytes.length; at += 65536) {
    crypto.getRandomValues(bytes.subarray(at, Math.min(at + 65536, bytes.length)));
  }

  bytes.set([0xff, 0xd8, 0xff, 0xe0]); // a JPEG's first bytes
  return bytes;
}

const hex = (hash) => hash.slice("sha256:".length);

/** One signed call of a tablet (`device`: the tablet and its key). */
async function send(device, method, path, body) {
  const response = http.request(method, `${api}${path}`, body === undefined ? null : JSON.stringify(body), {
    headers: { Authorization: await deviceAuthorization(device.tablet, device.key, method, path), "Content-Type": "application/json", "Idempotency-Key": crypto.randomUUID() },
    tags: { name: path.replace(/[0-9a-f-]{36}/g, "{id}") },
  });
  if (response.status >= 500) serverErrors.add(1);
  return response;
}

/** Presign, then PUT the exact bytes unless the store already holds them (as the app's uploadBlob). */
async function upload(device, { content, contentType }) {
  const sha256 = hex(await sha256Bytes(content));
  const presigned = await send(device, "POST", "/api/v1/sync/blobs/presign", { sha256, size: content.length, contentType });
  if (!check(presigned, { "presign 200": (r) => r.status === 200 })) return;
  const target = presigned.json();
  if (!target.exists) {
    const put = http.put(target.url, content.buffer, { headers: target.headers ?? {}, tags: { name: "evidence PUT" } });
    if (put.status >= 500) serverErrors.add(1);
    if (!check(put, { "evidence PUT 2xx": (r) => r.status >= 200 && r.status < 300 })) return;
  }

  uploaded.add(1);
}

/** The operator's handwritten signature: its strokes and a small PNG of it. */
function handwriting(sequence) {
  const strokes = JSON.stringify({ width: 600, height: 200, strokes: [[{ x: 10, y: 20, t: 0 }, { x: 40 + sequence, y: 60, t: 16 }]] });
  const png = photo().subarray(0, 2048);
  png.set([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]); // a PNG's signature
  return { strokes, png };
}

/**
 * One signed command with its evidence (the app's signAndEnqueue and enqueue, without the outbox). `device` is the
 * tablet, its key and the operator; `entry` the sequence number, command type, record (its version is the envelope's)
 * and photo.
 */
async function signed(device, entry) {
  const { tablet, key, operator } = device;
  const { sequence, type, record, photo: shot } = entry;
  const now = new Date().toISOString();
  const { strokes, png } = handwriting(sequence);
  const envelope = {
    v: 1, envelopeId: uuidv7(), recordType: "fieldops.shift_entry", recordId: record.rootId, recordVersion: record.version,
    payloadHash: await payloadHash(record), evidence: [shot.ref], handwritten: await handwrittenHashes(strokes, png),
    signer: { userId: operator, role: "operator", deviceId: tablet.deviceId }, context: { deviceTime: now, appVersion: "load" },
  };
  const signedEnvelope = await signEnvelope(key, envelope);
  const payload = {
    record, envelope: signedEnvelope.envelope, deviceSignature: signedEnvelope.deviceSignature,
    captures: [{ sha256: shot.sha256, capturedAt: now, deviceId: tablet.deviceId, appVersion: "load", width: 1600, height: 1200 }],
    clock: { offsetMs: 0 },
  };
  const command = { commandId: uuidv7(), sequence, type, payload, deviceTime: now };
  const signature = toBase64Url(await sign(key, canonicalize(command)));
  const blobs = [
    { content: shot.content, contentType: "image/jpeg" },
    { content: new TextEncoder().encode(strokes), contentType: "application/json" },
    { content: png, contentType: "image/png" },
  ];
  return { command: { ...command, signature }, blobs };
}

/** A fresh photo and how a record names it. */
async function capturedPhoto() {
  const content = photo();
  const sha256 = hex(await sha256Bytes(content));
  return { ref: `sha256:${sha256}`, sha256, content };
}

/** What the tablet knows of its site after a first pull: its machine's hour meter and the operator; null when missing. */
async function siteOf(device, data) {
  const pulled = await send(device, "GET", "/api/v1/sync/changes");
  if (!check(pulled, { "snapshot 200": (r) => r.status === 200 })) return null;
  const { assets = [], meters = [], users = [] } = upserted(pulled.json().changes);
  const machine = assets.find((a) => a.code === data.machines[(__VU - 1) % data.machines.length]);
  const meter = machine && meters.find((m) => isHourMeterOf(machine, m));
  if (!check(null, { "the tablet's machine, its hour meter and a field user": () => meter !== undefined && users.length > 0 })) return null;
  return { meter, operator: users[(__VU - 1) % users.length].id };
}

/** The rows of a pull by collection, without the deletions. */
const upserted = (changes) => Object.fromEntries(Object.entries(changes).map(([name, collection]) => [name, collection?.upserts ?? []]));

const isHourMeterOf = (machine, meter) => meter.assetId === machine.id && meter.status === "ok" && meter.kind === "hours";

/** Five entries one after the other on the tablet's machine, from the meter's initial reading: a start and an end each. */
async function shiftEntries(device, meter, data) {
  const work = [];
  let value = firstReading((__VU - 1) % data.machines.length);
  let sequence = 0;
  for (let e = 0; e < entries; e++) {
    const rootId = uuidv7();
    const startedAt = new Date(Date.now() - (entries - e) * 3_600_000).toISOString();
    const startShot = await capturedPhoto();
    const start = {
      rootId, version: 1, assetId: meter.assetId, meterId: meter.id, startedAt, startValue: value.toFixed(1),
      fuelStartPercent: 80, startPhoto: startShot.ref,
    };
    work.push(await signed(device, { sequence: ++sequence, type: "fieldops.shift_entry.start.v1", record: start, photo: startShot }));
    value += 0.8;
    const endShot = await capturedPhoto();
    const end = {
      rootId, version: 2, endedAt: new Date(Date.parse(startedAt) + 2_880_000).toISOString(), endValue: value.toFixed(1),
      fuelEndPercent: 60, endPhoto: endShot.ref,
    };
    work.push(await signed(device, { sequence: ++sequence, type: "fieldops.shift_entry.end.v1", record: end, photo: endShot }));
  }

  return work;
}

/** "conflict" is stored too: the entry is kept with the integrity flags it raised (ADR-0031 §8, ADR-0036). */
function count(results) {
  for (const result of results) {
    if (result.status === "accepted" || result.status === "conflict") {
      accepted.add(1);
      for (const flag of result.flags ?? []) flagged.add(1, { flag });
    } else {
      notAccepted.add(1, { status: result.status, code: result.code ?? "none" });
      console.warn(`tablet ${__VU}: ${result.status} ${result.code ?? ""}`);
    }
  }
}

/** As the app: the evidence of a batch first, then the batch; the receipts answer each command. */
async function sendBatches(device, work) {
  for (let at = 0; at < work.length; at += perBatch) {
    const batch = work.slice(at, at + perBatch);
    for (const blob of batch.flatMap((item) => item.blobs)) await upload(device, blob);
    const started = Date.now();
    const response = await send(device, "POST", "/api/v1/sync/batches", { commands: batch.map((item) => item.command) });
    batchDuration.add(Date.now() - started);
    if (check(response, { "batch 200": (r) => r.status === 200 })) count(response.json().results);
  }
}

export async function shiftChange(data) {
  const tablet = data.tablets[(__VU - 1) % data.tablets.length];
  const key = await tabletKey(tablet.jwk);
  sleep(Math.random() * arrivalSeconds);

  const site = await siteOf({ tablet, key }, data);
  if (site === null) return;
  const device = { tablet, key, operator: site.operator };
  await sendBatches(device, await shiftEntries(device, site.meter, data));
}

export function teardown(data) {
  const person = signIn(manager, company);
  for (const tablet of data.tablets) {
    http.post(`${api}/api/v1/identity/devices/${tablet.deviceId}/revoke`, null, bearer(person));
  }
}
