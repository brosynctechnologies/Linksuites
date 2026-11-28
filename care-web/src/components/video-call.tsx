"use client";

import { useEffect, useRef, useState } from "react";
import type { DailyCall } from "@daily-co/daily-js";
import type { VideoJoinDto } from "@/lib/types/theatre";
import { Notice } from "@/components/ui";

/**
 * Wave 4 (telemedicine): Daily Prebuilt embedded in the page, joined with the room URL and the meeting token the API handed out (the way
 * Daily documents tokens). Nothing is recorded. daily-js is an exact-pinned dependency (package-lock integrity), bundled and imported
 * dynamically here, so it loads only on the video pages and never from a CDN. If the embed can't load, the link opens the room in a new tab.
 */
export function VideoCall({ join }: { join: VideoJoinDto }) {
  const holder = useRef<HTMLDivElement>(null);
  const [failed, setFailed] = useState<string | null>(null);

  useEffect(() => {
    let call: DailyCall | null = null;
    let gone = false;
    import("@daily-co/daily-js")
      .catch(() => {
        throw new Error("The video service didn't load.");
      })
      .then(({ default: Daily }) => {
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
