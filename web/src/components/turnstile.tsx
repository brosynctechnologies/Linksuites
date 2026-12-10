"use client";

import { useEffect, useRef, useSyncExternalStore } from "react";
import {
  getBotCheckRequired,
  getTurnstileConfig,
  loadTurnstileScript,
  registerTurnstileWidget,
  setTurnstileToken,
  subscribeTurnstile,
  unregisterTurnstileWidget,
} from "@/lib/turnstile";

/**
 * Cloudflare Turnstile bot check for a protected form; place it just above the submit button.
 * Renders nothing while bot protection is off (or, with `afterFailure`, until a failed login asks for it).
 * `api()` picks up the token on its own. If Cloudflare can't be reached the form still submits without one.
 */
export function Turnstile({ afterFailure = false }: { afterFailure?: boolean }) {
  const config = useSyncExternalStore(subscribeTurnstile, getTurnstileConfig, () => null);
  const required = useSyncExternalStore(subscribeTurnstile, getBotCheckRequired, () => false);
  const siteKey = config?.enabled && (!afterFailure || required) ? config.siteKey : null;
  if (!siteKey) return null;
  return <TurnstileWidget siteKey={siteKey} />;
}

function TurnstileWidget({ siteKey }: { siteKey: string }) {
  const ref = useRef<HTMLDivElement>(null);

  useEffect(() => {
    let cancelled = false;
    let widgetId: string | undefined;
    loadTurnstileScript()
      .then((turnstile) => {
        if (cancelled || !ref.current) return;
        // Callbacks may fire before render() returns the id; setTurnstileToken handles an unknown id.
        const w: { id: string } = { id: "" };
        const id = turnstile.render(ref.current, {
          sitekey: siteKey,
          appearance: "interaction-only",
          callback: (token) => setTurnstileToken(w.id, token),
          "expired-callback": () => setTurnstileToken(w.id, null),
          "error-callback": () => setTurnstileToken(w.id, null, "error"),
        });
        if (!id) return;
        w.id = widgetId = id;
        registerTurnstileWidget(id);
      })
      .catch(() => {
        // Cloudflare unreachable: the form submits without a token.
      });
    return () => {
      cancelled = true;
      if (widgetId) {
        unregisterTurnstileWidget(widgetId);
        try {
          window.turnstile?.remove(widgetId);
        } catch {
          // Already gone.
        }
      }
    };
  }, [siteKey]);

  return <div ref={ref} />;
}
