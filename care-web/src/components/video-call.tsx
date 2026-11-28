"use client";

import { useEffect, useRef, useState } from "react";
import type { VideoJoinDto } from "@/lib/types/theatre";
import { Notice } from "@/components/ui";

/** The parts of Daily's call object (daily-js) used here. */
interface DailyCall {
  join(options: { url: string; token: string }): Promise<unknown>;
  destroy(): Promise<void>;
}
interface DailyIframeStatic {
  createFrame(parent: HTMLElement, options: { showLeaveButton?: boolean; iframeStyle?: Record<string, string> }): DailyCall;
}

/** Daily's browser build (from Daily's docs): it sets window.DailyIframe. */
// Pinned to an exact version: a new release must never reach the video page unreviewed.
const DAILY_JS = "https://unpkg.com/@daily-co/daily-js@0.95.0";

function loadDaily(): Promise<DailyIframeStatic> {
  const w = window as unknown as { DailyIframe?: DailyIframeStatic };
  if (w.DailyIframe) return Promise.resolve(w.DailyIframe);
  return new Promise((resolve, reject) => {
    const script = document.createElement("script");
    script.src = DAILY_JS;
    script.crossOrigin = "anonymous";
    script.async = true;
    script.onload = () => (w.DailyIframe ? resolve(w.DailyIframe) : reject(new Error("The video service didn't load.")));
    script.onerror = () => reject(new Error("The video service didn't load."));
    document.head.appendChild(script);
  });
}

/**
 * Wave 4 (telemedicine): Daily Prebuilt embedded in the page, joined with the room URL and the meeting token the API handed out (the way
 * Daily documents tokens). Nothing is recorded. If the embed can't load, the link opens the room in a new tab.
 */
export function VideoCall({ join }: { join: VideoJoinDto }) {
  const holder = useRef<HTMLDivElement>(null);
  const [failed, setFailed] = useState<string | null>(null);

  useEffect(() => {
    let call: DailyCall | null = null;
    let gone = false;
    loadDaily()
      .then((Daily) => {
        if (gone || !holder.current) return;
        call = Daily.createFrame(holder.current, {
          showLeaveButton: true,
          iframeStyle: { width: "100%", height: "100%", border: "0", borderRadius: "8px" },
        });
        return call.join({ url: join.roomUrl, token: join.token });
      })
      .catch((e: unknown) => setFailed(e instanceof Error ? e.message : "The video didn't start."));
    return () => {
      gone = true;
      void call?.destroy();
    };
  }, [join.roomUrl, join.token]);

  return (
    <div className="space-y-2">
      {failed && <Notice tone="error">{failed} Use the link below to open the call in a new tab.</Notice>}
      <div ref={holder} className="h-[70vh] min-h-96 w-full overflow-hidden rounded-panel border border-rule bg-slate-900" />
      <p className="text-xs text-muted">
        Trouble with the video here?{" "}
        <a href={join.joinUrl} target="_blank" rel="noopener noreferrer" className="font-bold text-scrub hover:underline">
          Open the call in a new tab
        </a>
        . Allow the camera and microphone when the browser asks.
      </p>
    </div>
  );
}
