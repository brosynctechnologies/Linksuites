"use client";

import { useRouter, useSearchParams } from "next/navigation";
import { useEffect } from "react";
import { SignIn } from "@/components/sign-in";
import { Loading } from "@/components/ui";
import { useHydrated, useSession } from "@/lib/session";

/**
 * Only paths on this console's own origin are allowed as `next`. Browsers treat "/\host", "//host" and paths with tabs or newlines
 * ("/\t/host") as other sites, so backslashes and control characters are refused and the rest must resolve to this origin.
 */
function safeNext(next: string | null, origin = typeof window === "undefined" ? "" : window.location.origin): string {
  if (!next || !origin || !next.startsWith("/") || next.includes("\\")) return "/";
  for (let i = 0; i < next.length; i++) {
    const code = next.charCodeAt(i);
    if (code < 0x20 || code === 0x7f) return "/";
  }
  try {
    const url = new URL(next, origin);
    return url.origin === origin ? `${url.pathname}${url.search}${url.hash}` : "/";
  } catch {
    return "/";
  }
}

export function LoginScreen() {
  const hydrated = useHydrated();
  const session = useSession();
  const router = useRouter();
  const next = safeNext(useSearchParams().get("next"));

  useEffect(() => {
    if (hydrated && session) router.replace(next);
  }, [hydrated, session, next, router]);

  if (!hydrated || session) return <Loading label="Opening the console…" />;
  return <SignIn />;
}
