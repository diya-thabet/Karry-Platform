/** A temporary address for a file the API sent; undefined where the browser cannot make one (tests). */
export function blobUrl(blob: Blob): string | undefined {
  return typeof URL.createObjectURL === "function" ? URL.createObjectURL(blob) : undefined;
}
