"use client";

import Link from "next/link";
import { Checkbox, linkClass } from "@/components/ui";
import type { PartnerCategory } from "@/lib/types";

export const PARTNER_CATEGORIES: { value: PartnerCategory; label: string }[] = [
  { value: "Mortgage", label: "Mortgage and home-loan offers" },
  { value: "Movers", label: "Moving quotes" },
  { value: "Interior", label: "Interior design and furnishing offers" },
];

export const partnerCategoryName = (c: PartnerCategory) => ({ Mortgage: "Mortgage", Movers: "Movers", Interior: "Interior" })[c];

/**
 * Opt-in to partner offers: every box starts unticked, and nothing is shared unless one is ticked. `shares` says what goes to the
 * partners (e.g. "your name, phone and this listing").
 */
export function PartnerOffersField({ value, onChange, shares }: { value: PartnerCategory[]; onChange: (v: PartnerCategory[]) => void; shares: string }) {
  const toggle = (c: PartnerCategory) => (on: boolean) => onChange(on ? [...value, c] : value.filter((x) => x !== c));
  return (
    <fieldset className="space-y-2 rounded-control border border-line p-3">
      <legend className="px-1 text-sm font-medium text-slate-700">Offers from our partners (optional)</legend>
      {PARTNER_CATEGORIES.map((c) => (
        <Checkbox key={c.value} checked={value.includes(c.value)} onChange={toggle(c.value)} label={c.label} />
      ))}
      <p className="text-xs text-slate-600">
        Tick a box only if you want offers. We then send {shares} to approved partners in those categories, and nothing else. You can withdraw
        any time in{" "}
        <Link href="/me/offers" className={linkClass}>
          Partner offers
        </Link>
        .
      </p>
    </fieldset>
  );
}
