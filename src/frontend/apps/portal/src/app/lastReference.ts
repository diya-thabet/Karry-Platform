/**
 * The support reference (the API's correlation ID) of the last failed action, so that a message to support can carry it
 * without the person copying it (US-P3-OPS-02 AC1). Kept in memory only: a reload forgets it.
 */
let last: string | undefined;

export function rememberReference(reference: string | undefined): void {
  last = reference ?? last;
}

export function lastReference(): string | undefined {
  return last;
}
