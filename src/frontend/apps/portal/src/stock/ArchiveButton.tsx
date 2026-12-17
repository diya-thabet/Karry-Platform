import { useMutation } from "@tanstack/react-query";
import { Button, useToast } from "@karry/ui";
import { useWithStepUp } from "../app/api";

export interface ArchiveButtonProps<R> {
  archived: boolean;
  /** Archives, or restores when the record is archived. */
  move: () => Promise<R | undefined>;
  onMoved: (saved: R) => Promise<void>;
  /** The button and the confirmation, for the action the button does now. */
  label: string;
  done: string;
}

/** Takes a record out of use or back: nothing is ever deleted. */
export function ArchiveButton<R>({ archived, move, onMoved, label, done }: ArchiveButtonProps<R>) {
  const withStepUp = useWithStepUp();
  const toast = useToast();
  const action = useMutation({
    mutationFn: async () => withStepUp(move),
    onSuccess: async (saved) => {
      if (saved) {
        toast({ status: "ok", title: done });
        await onMoved(saved);
      }
    },
  });

  return (
    <div>
      <Button variant={archived ? undefined : "secondary"} loading={action.isPending} onClick={() => { action.mutate(); }}>
        {label}
      </Button>
    </div>
  );
}
