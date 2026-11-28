"use client";

import { useApi } from "./use-api";

/**
 * Feature flags (Wave 4, docs/PLATFORM_API.md "Feature flags"): the flags a super admin turned on for the signed-in business, from
 * GET /api/me/flags (only flags that are on are listed). Not wired to any feature yet. While loading, on an error, or signed out,
 * every flag reads as off, so a flagged feature never shows by mistake.
 *
 * Usage: `const flags = useFlags(); if (flags.has(DEMO_FLAG)) { ... }`
 */
export const DEMO_FLAG = "demo";

export interface MyFlags {
  flags: string[];
}

export function useFlags(): { has: (key: string) => boolean; loaded: boolean } {
  const { data } = useApi<MyFlags>("/api/me/flags");
  const on = data?.flags ?? [];
  return { has: (key: string) => on.includes(key), loaded: data !== undefined };
}
