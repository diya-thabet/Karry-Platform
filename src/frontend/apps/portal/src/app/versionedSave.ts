import { useMutation } from "@tanstack/react-query";
import { useState } from "react";
import { useWithStepUp } from "./api";
import { handlesVersionConflict, isVersionConflict } from "./conflicts";
import type { VersionedRecord } from "./recordDraft";

export interface VersionedSaveOptions<R extends VersionedRecord> {
  /** Creates or changes the record; `expected` is the version the person chose to overwrite. */
  send: (expected: string | undefined) => Promise<R | undefined>;
  latest: () => Promise<R | undefined>;
  accept: (record: R) => void;
  /** After the person's own save. */
  onSaved: (record: R) => Promise<void>;
  /** After the person chose the other change. */
  onReloaded: (record: R) => Promise<void>;
}

/**
 * Saving a form others may change meanwhile (H-C1): a refused save raises `conflict`, and the person chooses between
 * saving their entries over the current version (`keepMine`) and showing the other change (`showTheirs`).
 */
export function useVersionedSave<R extends VersionedRecord>({ send, latest, accept, onSaved, onReloaded }: VersionedSaveOptions<R>) {
  const withStepUp = useWithStepUp();
  const [conflict, setConflict] = useState(false);
  const save = useMutation({
    meta: handlesVersionConflict,
    mutationFn: async (expected: string | undefined) => withStepUp(() => send(expected)),
    onError: (error) => { setConflict(isVersionConflict(error)); },
    onSuccess: async (saved) => {
      if (saved) {
        accept(saved);
        setConflict(false);
        await onSaved(saved);
      }
    },
  });

  const keepMine = async () => {
    const current = await latest();
    if (current) {
      save.mutate(current.version);
    }
  };
  const showTheirs = async () => {
    const current = await latest();
    if (current) {
      accept(current);
      setConflict(false);
      await onReloaded(current);
    }
  };

  return { save, conflict, keepMine, showTheirs };
}
