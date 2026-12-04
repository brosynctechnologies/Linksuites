"use client";

import { useApi } from "./use-api";

/**
 * Feature switches (docs/PLATFORM_API.md "Feature switches"): which of this app's features the admin console has turned off for the
 * signed-in business or user, from GET /api/me/features. The shell hides the nav items of features that are off and shows a short
 * notice instead of their pages. While loading, on an error or signed out nothing is hidden: the API refuses a feature that is off
 * (403 feature_off) whatever the app shows. "upgrade" features stay visible, with the page's own upgrade prompt.
 *
 * Usage: `const features = useFeatures(); if (features.isOff(featureFor(href))) ...`
 */
export interface MyFeatures {
  product: string | null;
  on: string[];
  off: string[];
  upgrade: string[];
}

/** The app's page groups and the catalogue feature each belongs to (FeatureCatalogue in the API). */
export const FEATURE_PAGES: Record<string, string> = {
  "/app/queue": "care.visits",
  "/app/visits": "care.visits",
  "/app/check-in": "care.visits",
  "/app/patients": "care.patients",
  "/app/appointments": "care.appointments",
  "/app/theatre": "care.theatre",
  "/app/beds": "care.inpatients",
  "/app/admissions": "care.inpatients",
  "/app/admit": "care.inpatients",
  "/app/wards": "care.inpatients",
  "/app/bills": "care.billing",
  "/app/price-list": "care.billing",
  "/app/reports": "care.reports",
  "/app/hmo": "care.hmo",
  "/app/lab": "care.lab",
  "/app/pharmacy": "care.pharmacy",
  "/app/maternity": "care.maternity",
  "/app/video": "care.telemedicine",
  "/app/branches": "care.branches",
  "/portal/appointments": "care.appointments",
  "/portal/bills": "care.billing",
  "/portal/pay": "care.billing",
  "/portal/results": "care.lab",
  "/portal/antenatal": "care.maternity",
  "/portal/video": "care.telemedicine",
};

/** The patient portal as a whole: off for a patient's clinic closes that patient's pages. */
export const PATIENT_PORTAL_FEATURE = "care.portal";

/** The feature a page or nav link belongs to: the longest page prefix that matches, if any. */
export function featureFor(path: string | null | undefined): string | undefined {
  if (!path) return undefined;
  const clean = path.split(/[?#]/)[0];
  let best: string | undefined;
  for (const prefix of Object.keys(FEATURE_PAGES))
    if ((clean === prefix || clean.startsWith(prefix + "/")) && (!best || prefix.length > best.length)) best = prefix;
  return best ? FEATURE_PAGES[best] : undefined;
}

/**
 * `business`: for a portal account (no clinic in the token), the tenant id of the patient's clinic being looked at; the API answers only
 * for a clinic the account is linked to, with the account's own overrides applied.
 */
export function useFeatures(
  enabled = true,
  business?: string,
): { isOff: (key: string | undefined) => boolean; isUpgrade: (key: string | undefined) => boolean; loaded: boolean } {
  const path = business ? `/api/me/features?business=${encodeURIComponent(business)}` : "/api/me/features";
  const { data } = useApi<MyFeatures>(enabled ? path : null);
  const off = data?.off ?? [];
  const upgrade = data?.upgrade ?? [];
  return {
    isOff: (key) => !!key && off.includes(key),
    isUpgrade: (key) => !!key && upgrade.includes(key),
    loaded: data !== undefined,
  };
}

/** Shown instead of a page whose feature is off. */
export function FeatureOffNotice() {
  return (
    <div role="status" className="mx-auto max-w-xl rounded-2xl border border-current/15 p-6 text-center">
      <h1 className="text-lg font-bold">This feature is turned off</h1>
      <p className="mt-2 text-sm opacity-75">It isn&apos;t available for your account right now. Contact support if you need it.</p>
    </div>
  );
}
