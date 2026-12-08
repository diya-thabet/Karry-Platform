import { scaleTicket } from "../testing/fakeApi";
import { sinceClose } from "./close";
import type { Reversal } from "./reversals";

const early = scaleTicket({ id: "t1", number: 1 });
const late = scaleTicket({ id: "t2", number: 2, flags: ["AFTER_CLOSE"] });
const reversal = (ticketId: string, status: string, decidedAt: string | null) => ({ ticketId, status, decidedAt }) as Reversal;
const close = { closedAt: "2026-12-03T17:00:00Z" };

describe("what came after a day's close (ADR-0051 §6)", () => {
  it("lists tickets that reached the server later, and reversals that took effect after the signature", () => {
    expect(sinceClose(close, [early, late], [reversal("t1", "effective", "2026-12-03T18:00:00Z")])).toEqual({ late: [late], reversed: [early] });
  });

  it("leaves out a reversal already effective at the close, still pending or declined", () => {
    const decided = [reversal("t1", "effective", "2026-12-03T17:00:00Z"), reversal("t1", "pending", null), reversal("t1", "declined", "2026-12-03T18:00:00Z")];

    expect(sinceClose(close, [early], decided)).toEqual({ late: [], reversed: [] });
  });
});
