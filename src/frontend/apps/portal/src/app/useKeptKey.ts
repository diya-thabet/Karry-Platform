import { useRef } from "react";
import { ApiError } from "@karry/api-client";

export interface KeptKey {
  /** Posts this body with its key: the same key until the body changes or the server has answered it. */
  send: <Answer>(body: unknown, post: (headers: { "Idempotency-Key": string }) => Promise<Answer>) => Promise<Answer>;
}

/** The modules whose own refusals only come from behind the key: the server has kept them for it. */
const ownRefusal = /^(inventory|maintenance)\./;

/** Refusals of the platform that only come from behind the key, so the server keeps them for it as well. */
const keptRefusals = new Set(["request.version_conflict", "auth.field_not_writable"]);

/**
 * Whether this posting itself was refused: nothing was posted, and the server would give this key the same answer for ever.
 * Any other failure (no network, too many requests, signed out) does not say what became of an earlier try.
 */
const refused = (error: unknown) => error instanceof ApiError && (ownRefusal.test(error.code) || keptRefusals.has(error.code));

/**
 * The `Idempotency-Key` of a posting that cannot be taken back: one key for as long as what is sent does not change and
 * no answer came, so sending the same again (a retry after a lost answer) replays the first posting instead of making a
 * second. Once it is answered, the same body is a new posting: two pieces may come back one after the other, and what
 * was refused may be posted once the stock has been put right.
 */
export function useKeptKey(): KeptKey {
  const last = useRef<{ body: string; key: string } | null>(null);
  return {
    send: async (body, post) => {
      const text = JSON.stringify(body);
      if (last.current?.body !== text) {
        last.current = { body: text, key: globalThis.crypto.randomUUID() };
      }

      try {
        const answer = await post({ "Idempotency-Key": last.current.key });
        last.current = null;
        return answer;
      } catch (error) {
        if (refused(error)) {
          last.current = null;
        }

        throw error;
      }
    },
  };
}
