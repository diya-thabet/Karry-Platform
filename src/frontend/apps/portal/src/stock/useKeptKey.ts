import { useRef } from "react";

export interface KeptKey {
  /** The key for this body: the same one until the body changes or the posting has gone through. */
  of: (body: unknown) => string;
  /** The posting went through: sending the same again is a second one. */
  posted: () => void;
}

/**
 * The `Idempotency-Key` of a posting that cannot be taken back: one key for as long as what is sent does not change and
 * no answer came, so sending the same again (a retry after a lost answer) replays the first posting instead of making a
 * second. Once it is answered, the same body is a new posting: two pieces may come back one after the other.
 */
export function useKeptKey(): KeptKey {
  const last = useRef<{ body: string; key: string } | null>(null);
  return {
    of: (body) => {
      const text = JSON.stringify(body);
      if (last.current?.body !== text) {
        last.current = { body: text, key: globalThis.crypto.randomUUID() };
      }

      return last.current.key;
    },
    posted: () => { last.current = null; },
  };
}
