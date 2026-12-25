/**
 * RFC 8785 JSON Canonicalization Scheme: the bytes a device signs, identical to the server's canonicalizer
 * (Karry.SharedKernel), both checked against tests/vectors/rfc8785.json. ECMAScript number serialization is the one
 * the RFC prescribes, so numbers go through JSON.stringify; object keys are sorted by UTF-16 code units.
 */
export function canonicalize(value: unknown): string {
  if (value === null) {
    return "null";
  }

  switch (typeof value) {
    case "boolean":
    case "string":
      return JSON.stringify(value);
    case "number":
      return numberText(value);
    case "object":
      return Array.isArray(value) ? arrayText(value) : objectText(value as Record<string, unknown>);
    default:
      throw new TypeError(`RFC 8785: a ${typeof value} is not JSON.`);
  }
}

function numberText(value: number): string {
  if (!Number.isFinite(value)) {
    throw new TypeError("RFC 8785: NaN and Infinity are not JSON.");
  }

  return JSON.stringify(value);
}

const arrayText = (items: unknown[]): string => `[${items.map((item) => canonicalize(item === undefined ? null : item)).join(",")}]`;

function objectText(value: Record<string, unknown>): string {
  const entries = Object.entries(value)
    .filter(([, item]) => item !== undefined)
    // Default sort compares UTF-16 code units, which is what the RFC requires (not locale order).
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0));
  return `{${entries.map(([key, item]) => `${JSON.stringify(key)}:${canonicalize(item)}`).join(",")}}`;
}
