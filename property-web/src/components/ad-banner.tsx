"use client";

import { useEffect, useRef, useState } from "react";
import { api } from "@/lib/api";
import { API_URL } from "@/lib/config";
import type { AdDto } from "@/lib/types";
import { cx } from "./styles";

/** Counts an impression or a click. Only the count is kept: no cookie, no visitor id, no third-party tracker. */
function countAd(id: string, kind: "Impression" | "Click") {
  try {
    void fetch(`${API_URL}/api/ads/${encodeURIComponent(id)}/events`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ kind }),
      keepalive: true,
    }).catch(() => {});
  } catch {
    /* counting never blocks the visitor */
  }
}

/**
 * Paid banners for a search or city page, each clearly labelled "Ad". Loaded in the browser (they rotate on each visit); nothing shows
 * when there are none or the API can't be reached. An impression counts once, when at least half the banner is on screen.
 */
export function AdBanners({ page, location, className }: { page: "search" | "city"; location?: string | null; className?: string }) {
  const [ads, setAds] = useState<AdDto[]>([]);
  useEffect(() => {
    const ctrl = new AbortController();
    const qs = new URLSearchParams({ page, ...(location ? { location } : {}) });
    api<AdDto[]>(`/api/ads?${qs}`, { auth: false, signal: ctrl.signal }).then(
      (a) => setAds(Array.isArray(a) ? a : []),
      () => {},
    );
    return () => ctrl.abort();
  }, [page, location]);
  if (ads.length === 0) return null;
  return (
    <div className={cx("space-y-3", className)}>
      {ads.map((ad) => (
        <AdBanner key={ad.id} ad={ad} />
      ))}
    </div>
  );
}

function AdBanner({ ad }: { ad: AdDto }) {
  const ref = useRef<HTMLElement>(null);
  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    if (typeof IntersectionObserver === "undefined") {
      countAd(ad.id, "Impression");
      return;
    }
    const observer = new IntersectionObserver(
      (entries) => {
        if (entries.some((e) => e.isIntersecting)) {
          countAd(ad.id, "Impression");
          observer.disconnect();
        }
      },
      { threshold: 0.5 },
    );
    observer.observe(el);
    return () => observer.disconnect();
  }, [ad.id]);

  return (
    <aside ref={ref} aria-label={`Advertisement from ${ad.advertiser}`} className="mx-auto w-full" style={{ maxWidth: ad.width }}>
      <a href={ad.linkUrl} target="_blank" rel="sponsored noopener noreferrer" onClick={() => countAd(ad.id, "Click")} className="relative block overflow-hidden rounded-panel border border-line bg-plaster-2">
        <img src={ad.imageUrl} alt={ad.altText} width={ad.width} height={ad.height} loading="lazy" decoding="async" className="block h-auto w-full" />
        <span className="absolute top-2 left-2 rounded bg-asphalt/80 px-1.5 py-0.5 text-[0.7rem] font-semibold tracking-wide text-white">Ad</span>
      </a>
      <p className="mt-1 text-right text-xs text-muted">Ad · {ad.advertiser}</p>
    </aside>
  );
}
