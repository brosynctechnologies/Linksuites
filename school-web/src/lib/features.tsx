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
  "/app/students": "school.students",
  "/app/promotion": "school.promotion",
  "/app/attendance": "school.attendance",
  "/app/attendance/subjects": "school.subject_attendance",
  "/app/scores": "school.results",
  "/app/results": "school.results",
  "/app/timetable": "school.timetable",
  "/app/assignments": "school.homework",
  "/app/lesson-plans": "school.lesson_plans",
  "/app/exams": "school.exams",
  "/app/questions": "school.cbt",
  "/app/cbt": "school.cbt",
  "/app/play": "school.play",
  "/app/class-devices": "school.class_devices",
  "/app/fees": "school.fees",
  "/app/fees/expenses": "school.expenses",
  "/app/library": "school.library",
  "/app/transport": "school.transport",
  "/app/hostel": "school.hostel",
  "/app/payroll": "school.payroll",
  "/app/payslips": "school.payroll",
  "/app/messages": "school.messages",
  "/app/announcements": "school.announcements",
  "/app/settings/sms": "platform.sms",
  "/app/branches": "school.branches",
  "/student/timetable": "school.timetable",
  "/student/assignments": "school.homework",
  "/student/cbt": "school.cbt",
  "/student/play": "school.play",
  "/student/results": "school.results",
  "/student/exams": "school.exams",
  "/student/announcements": "school.announcements",
  "/student/attendance": "school.attendance",
  "/parent/results": "school.results",
  "/parent/attendance": "school.attendance",
  "/parent/fees": "school.fees",
  "/parent/announcements": "school.announcements",
  "/parent/messages": "school.messages",
  "/parent/timetable": "school.timetable",
  "/parent/exams": "school.exams",
  "/parent/assignments": "school.homework",
  "/parent/library": "school.library",
  "/parent/transport": "school.transport",
  "/parent/hostel": "school.hostel",
};

/** The parent app as a whole: off for a child's school closes that child's pages. */
export const PARENT_PORTAL_FEATURE = "school.parent_portal";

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
 * `business`: for a parent (no school in the token), the tenant id of the child's school being looked at; the API answers only for a
 * school the account is linked to, with the parent's own overrides applied.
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
