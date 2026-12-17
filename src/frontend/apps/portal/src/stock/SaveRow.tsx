import { Button } from "@karry/ui";
import { VersionConflict } from "../app/VersionConflict";

export interface SaveRowProps {
  editable: boolean;
  /** Someone else changed the record since the form was filled. */
  conflict: boolean;
  busy: boolean;
  label: string;
  onKeepMine: () => void;
  onShowTheirs: () => void;
}

/** The end of a record's form: the choice after a refused save, and the save button for who may change it. */
export function SaveRow({ editable, conflict, busy, label, onKeepMine, onShowTheirs }: SaveRowProps) {
  return (
    <>
      {conflict && <VersionConflict busy={busy} onKeepMine={onKeepMine} onShowTheirs={onShowTheirs} />}
      {editable && (
        <div>
          <Button type="submit" loading={busy}>{label}</Button>
        </div>
      )}
    </>
  );
}
