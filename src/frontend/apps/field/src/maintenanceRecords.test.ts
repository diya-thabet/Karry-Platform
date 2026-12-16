import { breakdownRecord, fieldReportRecord, partLine } from "./maintenanceRecords";

const at = new Date("2026-12-16T10:00:00.000Z");

describe("the breakdown record (US-P4-MNT-08 AC3)", () => {
  const form = { breakdownId: "b1", assetId: "a1", description: "  Fuite d’huile  ", machineStopped: true, at, photoSha256: "e".repeat(64) };

  it("is what the server's strict reader takes, the description trimmed and the photo a sha256 reference", () => {
    expect(breakdownRecord(form)).toEqual({
      record: { breakdownId: "b1", assetId: "a1", description: "Fuite d’huile", machineStopped: true, reportedAt: "2026-12-16T10:00:00.000Z", photo: `sha256:${"e".repeat(64)}` },
    });
  });

  it("refuses an empty or too long description", () => {
    expect(breakdownRecord({ ...form, description: "   " })).toEqual({ refused: "description" });
    expect(breakdownRecord({ ...form, description: "x".repeat(1001) })).toEqual({ refused: "description" });
  });
});

describe("a part typed on a line", () => {
  it("reads a name with or without a quantity, with a comma too", () => {
    expect(partLine("Filtre à huile x2")).toEqual({ name: "Filtre à huile", quantity: 2 });
    expect(partLine("Graisse")).toEqual({ name: "Graisse", quantity: 1 });
    expect(partLine("Corde × 2,5")).toEqual({ name: "Corde", quantity: 2.5 });
  });

  it("refuses a line with no name or a quantity of zero", () => {
    expect(partLine("x2")).toBeUndefined();
    expect(partLine("Joint x0")).toBeUndefined();
  });
});

describe("the field report record (US-P4-MNT-09)", () => {
  const form = { reportId: "r1", workOrderId: "w1", at, doneTasks: [1, 0], hours: "1,5", parts: "Flexible x2\n\nJoint", complete: true, photoAfterSha256: "f".repeat(64) };

  it("makes a stretch of work that ends now, sorted lines done, parts, the after photo and the signed completion", () => {
    expect(fieldReportRecord(form)).toEqual({
      record: {
        reportId: "r1", workOrderId: "w1", at: "2026-12-16T10:00:00.000Z", doneTasks: [0, 1],
        labour: [{ start: "2026-12-16T08:30:00.000Z", end: "2026-12-16T10:00:00.000Z" }],
        parts: [{ name: "Flexible", quantity: 2 }, { name: "Joint", quantity: 1 }], meters: [], photos: [{ kind: "after", photo: `sha256:${"f".repeat(64)}` }], complete: true,
      },
    });
  });

  it("takes no hours and no photo as none, and refuses hours that are not a duration or a part that is not a line", () => {
    expect(fieldReportRecord({ ...form, hours: "", photoAfterSha256: null, parts: "" })).toMatchObject({ record: { labour: [], photos: [], parts: [] } });
    expect(fieldReportRecord({ ...form, hours: "25" })).toEqual({ refused: "hours" });
    expect(fieldReportRecord({ ...form, hours: "abc" })).toEqual({ refused: "hours" });
    expect(fieldReportRecord({ ...form, parts: "x2" })).toEqual({ refused: "parts" });
  });
});
