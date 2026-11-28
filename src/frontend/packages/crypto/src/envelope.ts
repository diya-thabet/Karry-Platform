import { canonicalize } from "./canonicalize";
import { sign, verify } from "./device";
import { fromBase64Url, toBase64Url, utf8 } from "./encoding";

/** A content hash as the envelope writes it: `sha256:` and 64 lowercase hex characters. */
export type ContentHash = `sha256:${string}`;

/**
 * What the tablet signs for a record (ADR-0033 §1, envelope v1). Optional members are left out, never `null`, and no
 * other member is allowed, so the canonical text is unambiguous; a new member means envelope v2.
 */
export interface SignatureEnvelopeV1 {
  v: 1;
  envelopeId: string;
  recordType: string;
  recordId: string;
  recordVersion: number;
  payloadHash: ContentHash;
  evidence?: ContentHash[];
  handwritten?: { strokesHash: ContentHash; imageHash: ContentHash };
  signer: { userId: string; role: string; deviceId: string };
  context: { deviceTime: string; appVersion: string; geo?: { lat: number; lon: number; acc: number } };
}

/** A signed envelope: its canonical text, that text's hash, and the device's ES256 signature over it (base64url). */
export interface SignedEnvelope {
  envelope: SignatureEnvelopeV1;
  canonical: string;
  envelopeHash: ContentHash;
  deviceSignature: string;
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const hash = /^sha256:[0-9a-f]{64}$/;
const recordType = /^[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*$/;
const deviceTime = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})$/;
export const maxEnvelopeEvidence = 20;

type Members = Record<string, unknown>;

const isObject = (value: unknown): value is Members => typeof value === "object" && value !== null && !Array.isArray(value);
const text = (value: unknown, max: number) => typeof value === "string" && value.length > 0 && value.length <= max;
const isWithin = (value: number, min: number, max: number) => Number.isFinite(value) && value >= min && value <= max;
const inRange = (value: unknown, min: number, max: number) => typeof value === "number" && isWithin(value, min, max);
const isUuid = (value: unknown) => typeof value === "string" && uuid.test(value);
const isHash = (value: unknown) => typeof value === "string" && hash.test(value);
const isRecordType = (value: unknown) => typeof value === "string" && value.length <= 100 && recordType.test(value);
const isDeviceTime = (value: unknown) => typeof value === "string" && deviceTime.test(value);
const isRecordVersion = (value: unknown) => typeof value === "number" && Number.isSafeInteger(value) && value >= 1;

/** The members of `value` are exactly `required` plus any of `optional`. */
function shape(value: unknown, required: string[], optional: string[] = []): value is Members {
  if (!isObject(value)) {
    return false;
  }

  const keys = Object.keys(value);
  return required.every((k) => keys.includes(k)) && keys.every((k) => required.includes(k) || optional.includes(k));
}

/** 1 to `maxEnvelopeEvidence` content hashes, none twice. */
function isEvidence(value: unknown): boolean {
  if (!Array.isArray(value) || value.length === 0 || value.length > maxEnvelopeEvidence) {
    return false;
  }

  return value.every(isHash) && new Set(value).size === value.length;
}

const isHandwritten = (value: unknown) => shape(value, ["strokesHash", "imageHash"]) && isHash(value.strokesHash) && isHash(value.imageHash);

const isSigner = (value: unknown) =>
  shape(value, ["userId", "role", "deviceId"]) && [isUuid(value.userId), isUuid(value.deviceId), text(value.role, 50)].every(Boolean);

const isContext = (value: unknown) =>
  shape(value, ["deviceTime", "appVersion"], ["geo"]) && isDeviceTime(value.deviceTime) && text(value.appVersion, 40);

const isGeo = (value: unknown) =>
  shape(value, ["lat", "lon", "acc"]) && [inRange(value.lat, -90, 90), inRange(value.lon, -180, 180), inRange(value.acc, 0, 100_000)].every(Boolean);

/** The rules after the members' check, in order: the first that fails names the problem (the geo rule runs once the context is valid). */
const rules: [string, (envelope: Members) => boolean][] = [
  ["v", (e) => e.v === 1],
  ["id", (e) => isUuid(e.envelopeId) && isUuid(e.recordId)],
  ["recordType", (e) => isRecordType(e.recordType)],
  ["recordVersion", (e) => isRecordVersion(e.recordVersion)],
  ["payloadHash", (e) => isHash(e.payloadHash)],
  ["evidence", (e) => !("evidence" in e) || isEvidence(e.evidence)],
  ["handwritten", (e) => !("handwritten" in e) || isHandwritten(e.handwritten)],
  ["signer", (e) => isSigner(e.signer)],
  ["context", (e) => isContext(e.context)],
  ["geo", (e) => !("geo" in (e.context as Members)) || isGeo((e.context as Members).geo)],
];

const topRequired = ["v", "envelopeId", "recordType", "recordId", "recordVersion", "payloadHash", "signer", "context"];
const topOptional = ["evidence", "handwritten"];

/**
 * Why `value` is not a valid envelope v1, or `null` when it is. The server applies the same rules
 * (`SignatureEnvelopeV1.Problem`), and both pass `tests/vectors/signature-envelope.json`, so the tablet never signs an
 * envelope the server would refuse.
 */
export function envelopeProblem(value: unknown): string | null {
  if (!shape(value, topRequired, topOptional)) {
    return "members";
  }

  return rules.find(([, valid]) => !valid(value))?.[0] ?? null;
}

/** `sha256:` + hex of SHA-256 over bytes. */
export async function sha256Bytes(value: Uint8Array<ArrayBuffer>): Promise<ContentHash> {
  const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", value));
  return `sha256:${Array.from(digest, (b) => b.toString(16).padStart(2, "0")).join("")}`;
}

/** `sha256:` + hex of SHA-256 over UTF-8 text. */
export const sha256Text = (value: string): Promise<ContentHash> => sha256Bytes(utf8(value));

/**
 * The `handwritten` member of an envelope (ADR-0033 §2): the hashes of the strokes text and of the PNG exactly as they
 * are uploaded as evidence blobs, so the blobs the server keeps are bound to what the tablet signed.
 */
export async function handwrittenHashes(strokesJson: string, png: Uint8Array<ArrayBuffer>): Promise<NonNullable<SignatureEnvelopeV1["handwritten"]>> {
  return { strokesHash: await sha256Text(strokesJson), imageHash: await sha256Bytes(png) };
}

/** The hash of a record's payload that the envelope signs: SHA-256 over its RFC 8785 form. */
export const payloadHash = (payload: unknown): Promise<ContentHash> => sha256Text(canonicalize(payload));

/** Checks the envelope, then signs its canonical text with the device key (ES256, IEEE P1363). */
export async function signEnvelope(privateKey: CryptoKey, envelope: SignatureEnvelopeV1): Promise<SignedEnvelope> {
  const problem = envelopeProblem(envelope);
  if (problem) {
    throw new TypeError(`Not a valid signature envelope (${problem}).`);
  }

  const canonical = canonicalize(envelope);
  return { envelope, canonical, envelopeHash: await sha256Text(canonical), deviceSignature: toBase64Url(await sign(privateKey, canonical)) };
}

/** Checks a device signature over an envelope (what the server does on receipt). */
export async function verifyEnvelope(publicKey: CryptoKey, envelope: SignatureEnvelopeV1, deviceSignature: string): Promise<boolean> {
  return envelopeProblem(envelope) === null
    && verify(publicKey, canonicalize(envelope), fromBase64Url(deviceSignature) as Uint8Array<ArrayBuffer>);
}
