import type { ImportJob } from "../types";
import { file, json, on, problem, type Route } from "../http";
import type { FakeState } from "../state";
import type { FakeApiOptions } from "../types";

const workbook = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

type Report = NonNullable<FakeApiOptions["importReport"]>;

/** One job being read or acted on: the fake's state, the report its validation finds, and where the job is. */
interface JobAt {
  s: FakeState;
  report: Report;
  index: number;
  job: ImportJob;
}

/** What the validation of every uploaded file finds (default: one site to create, no issue). */
const reportOf = (options: FakeApiOptions): Report => options.importReport ?? { issues: [], rows: [{ row: 2, key: "CAR-NORD", action: "create" }] };

const errorsIn = (report: Report) => report.issues.filter((i) => i.severity === "error").length;

const countOf = (report: Report, action: string) => report.rows.filter((r) => r.action === action).length;

/** The job's next state, each change at the next second. */
function save(s: FakeState, index: number, next: Partial<ImportJob>): Response {
  s.importSteps += 1;
  s.imports[index] = { ...s.imports[index], ...next, changedAt: `2026-10-28T08:00:${String(s.importSteps).padStart(2, "0")}Z` } as ImportJob;
  return json(200, s.imports[index]);
}

/** Reading a job runs the worker's pending step: a validation, then a commit. */
function read({ s, report, index, job }: JobAt): Response {
  if (job.status === "validating") {
    const errors = errorsIn(report);
    return save(s, index, { status: "validated", rows: report.rows.length + errors, errors, warnings: report.issues.length - errors, created: 0, updated: 0, unchanged: 0 });
  }

  if (job.status === "committing") {
    return save(s, index, { status: "committed", created: countOf(report, "create"), updated: countOf(report, "update"), unchanged: countOf(report, "unchanged") });
  }

  return json(200, job);
}

/** A job's own routes: read it, its issues, its planned rows, commit it, discard it. */
function jobPart(at: JobAt, part: string): Response {
  const { s, report, index } = at;
  switch (part) {
    case "":
      return read(at);
    case "issues":
      return json(200, { items: report.issues, nextCursor: null });
    case "rows":
      return json(200, { items: errorsIn(report) > 0 ? [] : report.rows, nextCursor: null });
    case "commit":
      return errorsIn(report) > 0 ? problem(422, "imports.job_has_errors") : save(s, index, { status: "committing" });
    case "discard":
      return save(s, index, { status: "discarded" });
    default:
      return problem(404, "test.unknown_route");
  }
}

const upload = (s: FakeState) => on("POST", /^\/api\/v1\/imports$/, ({ url }) => {
  const job: ImportJob = {
    id: `0192f0c1-0000-7000-8000-00000000900${String(s.imports.length + 1)}`, kind: url.searchParams.get("kind") ?? "", fileName: url.searchParams.get("fileName") ?? "",
    size: 4, sha256: "b".repeat(64), status: "validating", rows: 0, errors: 0, warnings: 0, created: 0, updated: 0, unchanged: 0, scanner: null,
    uploadedAt: "2026-10-28T08:00:00Z", changedAt: "2026-10-28T08:00:00Z", fileKept: true,
  };
  s.imports.unshift(job);
  return json(202, job);
});

const job = (s: FakeState, options: FakeApiOptions) => on("*", /^\/api\/v1\/imports\/([^/]+)(?:\/([^/]+))?$/, (_, [id, part = ""]) => {
  const index = s.imports.findIndex((j) => j.id === id);
  const found = s.imports[index];
  return found ? jobPart({ s, report: reportOf(options), index, job: found }, part) : problem(404, "imports.job_not_found");
});

/**
 * The Imports API with the worker's steps run at the next read of the job: an upload is "validating", then
 * "validated" with the report of `options.importReport`; a commit is "committing", then "committed".
 */
export function importsRoutes(s: FakeState, options: FakeApiOptions): Route[] {
  return [
    on("GET", /^\/api\/v1\/imports\/templates$/, () => file([0x50, 0x4b, 0x03, 0x04], workbook)),
    upload(s),
    on("GET", /^\/api\/v1\/imports$/, () => json(200, { items: s.imports, nextCursor: null })),
    job(s, options),
  ];
}
