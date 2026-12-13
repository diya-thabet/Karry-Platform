import { useState } from "react";
import { useAccess } from "../app/api";
import type { IntegrityFlag } from "./api";
import { CasesManagePermission } from "./casesApi";
import { GroupBar, GroupBox } from "./GroupFlags";

const groupable = (flag: IntegrityFlag) => flag.closedAt === null && !flag.caseId;

/**
 * Several flags into one case (US-P3-INT-01 AC3): a box on each flag that can take one, and a bar once two are ticked.
 * Only flags still listed count, so a filter never leaves a hidden one in the case.
 */
export function useGrouping(rows: IntegrityFlag[]) {
  const { can } = useAccess();
  const [ticked, setTicked] = useState<ReadonlySet<string>>(new Set());
  const chosen = rows.filter((flag) => ticked.has(flag.id) && groupable(flag));
  const toggle = (id: string) => {
    setTicked((before) => {
      const after = new Set(before);
      if (!after.delete(id)) {
        after.add(id);
      }

      return after;
    });
  };

  return {
    bar: chosen.length > 1 ? <GroupBar flags={chosen} /> : null,
    box: (flag: IntegrityFlag) => can(CasesManagePermission) && groupable(flag)
      ? <GroupBox flag={flag} checked={ticked.has(flag.id)} onChange={() => { toggle(flag.id); }} />
      : null,
  };
}
