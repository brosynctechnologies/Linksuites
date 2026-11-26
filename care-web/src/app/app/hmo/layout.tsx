import type { Metadata } from "next";
import type { ReactNode } from "react";
import { SubNav } from "@/components/sub-nav";

export const metadata: Metadata = { title: "HMO claims" };

const HMO_NAV = [
  { href: "/app/hmo", label: "Claims", exact: true },
  { href: "/app/hmo/providers", label: "HMOs" },
  { href: "/app/hmo/debtors", label: "HMO debtors" },
];

/** Wave 4: HMO claims, the clinic's HMOs and what each HMO owes, under one set of section links. */
export default function HmoLayout({ children }: { children: ReactNode }) {
  return (
    <div>
      <SubNav items={HMO_NAV} label="HMO claims" />
      {children}
    </div>
  );
}
