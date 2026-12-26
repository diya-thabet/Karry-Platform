import { renderHook } from "@testing-library/react";
import { ApiError } from "@karry/api-client";
import { useKeptKey } from "./useKeptKey";

const body = { lines: [1] };

/** Sends the same body as often as there are answers, and gives the keys it went with. */
async function keysOver(answers: readonly (Error | null)[]) {
  const { result } = renderHook(() => useKeptKey());
  const keys: string[] = [];
  for (const answer of answers) {
    await result.current.send(body, (headers) => {
      keys.push(headers["Idempotency-Key"]);
      return answer ? Promise.reject(answer) : Promise.resolve();
    }).catch(() => undefined);
  }

  return keys;
}

describe("the kept key of a posting", () => {
  it.each([
    ["no answer came", new TypeError("Failed to fetch")],
    ["the server failed", new ApiError(500, "http.error", undefined)],
    ["the first try is still running", new ApiError(409, "idempotency.request_in_progress", undefined)],
    ["there were too many requests", new ApiError(429, "http.error", undefined)],
    ["the person was not let in", new ApiError(403, "auth.forbidden", undefined)],
    ["the request was not valid", new ApiError(400, "request.invalid", undefined)],
  ])("stays the same when %s: the first try may have posted", async (_, answer) => {
    const [first, second] = await keysOver([answer, null]);
    expect(second).toBe(first);
  });

  it.each([
    ["it was posted", null],
    ["the stock refused it", new ApiError(409, "inventory.stock_short", undefined)],
    ["the work order was refused", new ApiError(400, "maintenance.workorder_tasks_invalid", undefined)],
    ["the record had changed", new ApiError(409, "request.version_conflict", undefined)],
    ["a cost was sent by someone who may not give one", new ApiError(403, "auth.field_not_writable", undefined)],
  ])("is a new one once %s: the server would only repeat its answer", async (_, answer) => {
    const [first, second] = await keysOver([answer, null]);
    expect(second).not.toBe(first);
  });

  it("is a new one for another body", async () => {
    const { result } = renderHook(() => useKeptKey());
    const keys: string[] = [];
    for (const sent of [{ lines: [1] }, { lines: [2] }]) {
      await result.current.send(sent, (headers) => {
        keys.push(headers["Idempotency-Key"]);
        return Promise.reject(new TypeError("Failed to fetch"));
      }).catch(() => undefined);
    }

    expect(keys[1]).not.toBe(keys[0]);
  });
});
