"use client";

import { useState } from "react";
import type { EmbedDto } from "@/lib/types";
import { ExternalIcon, PlayIcon } from "@/components/icons";
import { linkClass } from "@/components/styles";

/**
 * The only player origins the page will ever frame. The API builds `embedUrl` from the same allow-list; this check is a second
 * line, so a bad value can never turn into an arbitrary iframe.
 */
const PLAYERS: Record<EmbedDto["provider"], string> = {
  YouTube: "https://www.youtube-nocookie.com/embed/",
  Vimeo: "https://player.vimeo.com/video/",
  Matterport: "https://my.matterport.com/show/?m=",
};

const NAME: Record<EmbedDto["provider"], string> = { YouTube: "YouTube", Vimeo: "Vimeo", Matterport: "Matterport" };

/** The player URL that starts playing at once: it only loads after the visitor pressed play. */
function playUrl(e: EmbedDto): string | null {
  if (!e.embedUrl.startsWith(PLAYERS[e.provider])) return null;
  if (e.provider === "Matterport") return `${e.embedUrl}&play=1`;
  return `${e.embedUrl}${e.embedUrl.includes("?") ? "&" : "?"}autoplay=1`;
}

/**
 * A click-to-play tour or video. Until the visitor presses play nothing loads from YouTube, Vimeo or Matterport (no cookies,
 * no request): the poster is the listing's own photo. YouTube plays from youtube-nocookie.com and Vimeo with do-not-track.
 * The provider's own page is always linked as a fallback.
 */
export function TourEmbed({ embed, label, poster }: { embed: EmbedDto; label: string; poster?: string | null }) {
  const [playing, setPlaying] = useState(false);
  const src = playUrl(embed);
  const is3d = embed.provider === "Matterport";
  return (
    <figure className="space-y-2">
      <div className="relative aspect-video overflow-hidden rounded-panel bg-asphalt">
        {playing && src ? (
          <iframe
            src={src}
            title={`${label} (${NAME[embed.provider]})`}
            className="absolute inset-0 h-full w-full border-0"
            allow="autoplay; fullscreen; picture-in-picture; xr-spatial-tracking; encrypted-media"
            allowFullScreen
            loading="lazy"
            referrerPolicy="strict-origin-when-cross-origin"
            sandbox="allow-scripts allow-same-origin allow-presentation allow-popups allow-popups-to-escape-sandbox"
          />
        ) : (
          <button
            type="button"
            onClick={() => setPlaying(true)}
            disabled={!src}
            className="group absolute inset-0 flex h-full w-full items-center justify-center"
            aria-label={`Play the ${label.toLowerCase()} from ${NAME[embed.provider]}`}
          >
            {poster && (
              <img src={poster} alt="" loading="lazy" className="absolute inset-0 h-full w-full object-cover opacity-70 transition group-hover:opacity-60" />
            )}
            <span className="relative flex flex-col items-center gap-2 text-white">
              <span className="flex h-16 w-16 items-center justify-center rounded-full bg-black/60 ring-2 ring-white/80 transition group-hover:scale-105">
                <PlayIcon className="h-7 w-7" />
              </span>
              <span className="rounded bg-black/60 px-2 py-0.5 text-sm font-semibold">{is3d ? "Start the 3D tour" : "Play video"}</span>
            </span>
          </button>
        )}
      </div>
      <figcaption className="flex flex-wrap items-center justify-between gap-2 text-xs text-muted">
        <span>{playing ? `Playing from ${NAME[embed.provider]}.` : `Loads from ${NAME[embed.provider]} when you press play.`}</span>
        <a href={embed.watchUrl} target="_blank" rel="noopener noreferrer" className={`${linkClass} inline-flex min-h-11 items-center gap-1.5`}>
          <ExternalIcon className="h-4 w-4" /> Open on {NAME[embed.provider]}
        </a>
      </figcaption>
    </figure>
  );
}
