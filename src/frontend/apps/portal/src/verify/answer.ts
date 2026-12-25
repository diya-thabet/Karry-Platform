import { ApiError, type ApiClient } from "@karry/api-client";
import type { VerifiedDocument, VerifyAddress } from "./verify";

/** What the verification page knows of the document it was opened for. */
export type Answer =
  | { state: "checking" }
  | { state: "verified"; document: VerifiedDocument }
  | { state: "not-found" }
  | { state: "limited" }
  | { state: "failed"; correlationId?: string | undefined };

/** The document behind the address, and whether a PDF of this hash is the issued one. */
export async function verify(api: ApiClient, address: VerifyAddress, pdfHash?: string): Promise<VerifiedDocument> {
  const { data } = await api.POST("/api/v1/documents/verify/{envelopeId}", {
    params: { path: { envelopeId: address.envelopeId } },
    body: { token: address.token, pdfHash: pdfHash ?? null },
  });
  if (!data) {
    throw new Error("The verification answer has no body.");
  }

  return data;
}

/** Why the document is not shown: unknown, asked too often, or a failure to retry. */
export function failure(error: unknown): Answer {
  if (error instanceof ApiError && error.code === "documents.not_found") {
    return { state: "not-found" };
  }

  if (error instanceof ApiError && error.status === 429) {
    return { state: "limited" };
  }

  return { state: "failed", correlationId: error instanceof ApiError ? error.correlationId : undefined };
}
