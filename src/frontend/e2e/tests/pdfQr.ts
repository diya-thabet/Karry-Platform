import { constants, inflateSync } from "node:zlib";
import jsQR from "jsqr";

interface GreyImage { width: number; height: number; length: number }

/** The size of an 8-bit grey, Flate-compressed image, from its header; null for any other image. */
function greyImage(header: string): GreyImage | null {
  const number = (name: string) => Number(new RegExp(`/${name} (\\d+)`).exec(header)?.[1] ?? NaN);
  const grey = ["/ColorSpace/DeviceGray", "/Filter/FlateDecode"].every((part) => header.includes(part)) && number("BitsPerComponent") === 8;
  return grey ? { width: number("Width"), height: number("Height"), length: number("Length") } : null;
}

/** What the QR code in the image says; `stream` starts at the image's compressed bytes. Null when it holds no code. */
function decoded({ width, height, length }: GreyImage, stream: Buffer): string | null {
  // PDFsharp ends its Flate streams without the final block marker zlib expects: inflate what is there.
  const grey = inflateSync(stream.subarray(0, length), { finishFlush: constants.Z_SYNC_FLUSH });
  const rgba = new Uint8ClampedArray(width * height * 4);
  for (let i = 0; i < width * height; i++) {
    rgba.set([grey[i] ?? 255, grey[i] ?? 255, grey[i] ?? 255, 255], i * 4);
  }

  return jsQR(rgba, width, height)?.data ?? null;
}

/**
 * The address in a Karry PDF's QR code, read as a phone would (demo step 5): the PDF's grey images (the QR is drawn as an
 * 8-bit grey image, Flate-compressed, ADR-0040 §3; signature images are in colour) are inflated and decoded with jsQR.
 */
export function qrAddressOf(pdf: Buffer): string {
  const text = pdf.toString("latin1");
  const images = /<<([^>]*\/Subtype\/Image[^>]*)>>\s*stream\r?\n/g;
  for (let match = images.exec(text); match; match = images.exec(text)) {
    const image = greyImage(match[1] ?? "");
    const address = image && decoded(image, pdf.subarray(match.index + match[0].length));
    if (address) {
      return address;
    }
  }

  throw new Error("The PDF has no readable QR code.");
}
