import type { ImportJob } from "../types";
import { file, json, on, problem, type Route } from "../http";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const workbook = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

/**
 * The Imports API with the worker's steps run at the next read of the job: an upload is "validating", then
 * "validated" with the report of `options.importReport`; a commit is "committing", then "committed".
 */
export function importsRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  const { imports } = s;
  const report = () => options.importReport ?? { issues: [], rows: [{ row: 2, key: "CAR-NORD", action: "create" }] };
  const errors = () => report().issues.filter((i) => i.severity === "error").length;
  const count = (action: string) => report().rows.filter((r) => r.action === action).length;

  /** The job's next state, each change at the next second. */
  const save = (index: number, next: Partial<ImportJob>) => {
    s.importSteps += 1;
    imports[index] = { ...imports[index], ...next, changedAt: `2026-10-28T08:00:${String(s.importSteps).padStart(2, "0")}Z` } as ImportJob;
    return json(200, imports[index]);
  };

  /** Reading a job runs the worker's pending step. */
  const read = (index: number, job: ImportJob) => {
    if (job.status === "validating") {
      const failed = errors();
      return save(index, { status: "validated", rows: report().rows.length + failed, errors: failed, warnings: report().issues.length - failed, created: 0, updated: 0, unchanged: 0 });
    }

    return job.status === "committing" ? save(index, { status: "committed", created: count("create"), updated: count("update"), unchanged: count("unchanged") }) : json(200, job);
  };

  const upload = on("POST", /^\/api\/v1\/imports$/, ({ url }) => {
    const job: ImportJob = {
      id: `0192f0c1-0000-7000-8000-00000000900${String(imports.length + 1)}`, kind: url.searchParams.get("kind") ?? "", fileName: url.searchParams.get("fileName") ?? "",
      size: 4, sha256: "b".repeat(64), status: "validating", rows: 0, errors: 0, warnings: 0, created: 0, updated: 0, unchanged: 0, scanner: null,
      uploadedAt: "2026-10-28T08:00:00Z", changedAt: "2026-10-28T08:00:00Z", fileKept: true,
    };
    imports.unshift(job);
    return json(202, job);
  });

  const job = on("*", /^\/api\/v1\/imports\/([^/]+)(?:\/([^/]+))?$/, (_, [id, part]) => {
    const index = imports.findIndex((j) => j.id === id);
    const found = imports[index];
    if (!found) {
      return problem(404, "imports.job_not_found");
    }

    switch (part) {
      case "":
        return read(index, found);
      case "issues":
        return json(200, { items: report().issues, nextCursor: null });
      case "rows":
        return json(200, { items: errors() > 0 ? [] : report().rows, nextCursor: null });
      case "commit":
        return errors() > 0 ? problem(422, "imports.job_has_errors") : save(index, { status: "committing" });
      case "discard":
        return save(index, { status: "discarded" });
      default:
        return problem(404, "test.unknown_route");
    }
  });

  return [
    on("GET", /^\/api\/v1\/imports\/templates$/, () => file([0x50, 0x4b, 0x03, 0x04], workbook)),
    upload,
    on("GET", /^\/api\/v1\/imports$/, () => json(200, { items: imports, nextCursor: null })),
    job,
  ];
}
