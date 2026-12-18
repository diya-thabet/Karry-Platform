import { useRef } from "react";

/**
 * The `Idempotency-Key` of a posting that cannot be taken back: one key for as long as what is sent does not change,
 * so sending the same again (a retry after a lost answer) replays the first posting instead of making a second.
 */
export function useKeptKey(): (body: unknown) => string {
  const last = useRef<{ body: string; key: string } | null>(null);
  return (body) => {
    const text = JSON.stringify(body);
    if (last.current?.body !== text) {
      last.current = { body: text, key: globalThis.crypto.randomUUID() };
    }

    return last.current.key;
  };
}
