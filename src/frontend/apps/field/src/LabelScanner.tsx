import { useEffect, useRef, useState } from "react";
import { ScanLine, X } from "lucide-react";
import { useTranslation } from "@karry/i18n";
import { Button } from "@karry/ui";
import type { QrScanner } from "./machines";

/** The camera while a label is looked for: it stops at the first code read, given to `onCode`. */
function useScan(scanner: QrScanner, onCode: (text: string) => void) {
  const [scanning, setScanning] = useState(false);
  const [cameraFailed, setCameraFailed] = useState(false);
  const video = useRef<HTMLVideoElement>(null);

  useEffect(() => {
    const element = video.current;
    if (!scanning || !element) {
      return;
    }

    let stop: (() => void) | null = null;
    let active = true;
    scanner.start(element, (code) => {
      if (active) {
        setScanning(false);
        onCode(code);
      }
    }).then((stopper) => {
      if (active) {
        stop = stopper;
      } else {
        stopper();
      }
    }).catch(() => {
      if (active) {
        setScanning(false);
        setCameraFailed(true);
      }
    });
    return () => {
      active = false;
      stop?.();
    };
  }, [scanning, scanner, onCode]);

  const start = () => { setCameraFailed(false); setScanning(true); };
  const stop = () => { setScanning(false); };
  return { video, scanning, cameraFailed, start, stop };
}

/** Shows the back camera until it reads one QR code, given to `onCode` (a stable function: another one starts the camera again). */
export function LabelScanner({ scanner, camera, failed, onCode }: {
  scanner: QrScanner;
  /** The name of the camera's picture: what to aim at. */
  camera: string;
  /** What to do when the camera cannot be used. */
  failed: string;
  onCode: (text: string) => void;
}) {
  const { t } = useTranslation();
  const { video, scanning, cameraFailed, start, stop } = useScan(scanner, onCode);
  return (
    <>
      {!scanning && (
        <Button block onClick={start} className="min-h-20 text-xl">
          <ScanLine aria-hidden className="size-8" />
          {t("field.machines.scan")}
        </Button>
      )}
      {scanning && (
        <div className="flex flex-col gap-3">
          <video ref={video} muted playsInline aria-label={camera} className="aspect-video w-full rounded-xl bg-black object-cover" />
          <Button variant="secondary" onClick={stop}>
            <X aria-hidden className="size-5" />
            {t("field.machines.stop")}
          </Button>
        </div>
      )}
      {cameraFailed && <p role="alert" className="font-medium text-danger">{failed}</p>}
    </>
  );
}
