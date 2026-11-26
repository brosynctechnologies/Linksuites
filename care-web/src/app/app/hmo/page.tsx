"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { lagosToday, money, plural } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { canHandleHmo } from "@/lib/roles";
import { qs, useApi } from "@/lib/use-api";
import { CLAIM_STATUS, monthLabel, type HmoClaimDto, type HmoClaimStatus, type HmoClaimSummaryDto, type HmoProviderDto } from "@/lib/types/hmo";
import { ApiErrorView, Badge, Button, Card, CaseSheet, EmptyState, ErrorBox, Input, NoAccess, PageHeader, PageLoader, SectionTitle, Select, caseRowClass } from "@/components/ui";

/**
 * Wave 4: HMO claims (the cashier and the medical director). Make this month's (or an earlier month's) claim for an HMO from the bills split
 * with it, and find claims by HMO and status. One generic claim file (PDF and CSV) for any HMO.
 */
export default function HmoClaimsPage() {
  const { access } = useCare();
  const allowed = canHandleHmo(access);
  const [providerId, setProviderId] = useState("");
  const [status, setStatus] = useState<HmoClaimStatus | "">("");
  const providers = useApi<HmoProviderDto[]>(allowed ? "/api/care/hmo/providers" : null);
  const claims = useApi<HmoClaimSummaryDto[]>(allowed ? `/api/care/hmo/claims${qs({ providerId: providerId || undefined, status: status || undefined })}` : null);

  if (!allowed) return <NoAccess text="HMO claims are for the cashier and the medical director." />;
  if (claims.error && !claims.data) return <ApiErrorView error={claims.error} onRetry={claims.reload} />;

  return (
    <div className="space-y-6">
      <PageHeader title="HMO claims" subtitle="A claim for each HMO and month, from the bills you split with it. Track it by hand until it is paid." />
      <NewClaim providers={providers.data ?? []} />
      <section className="space-y-3">
        <SectionTitle>Claims</SectionTitle>
        <div className="grid gap-3 sm:grid-cols-2">
          <Select label="HMO" value={providerId} onChange={(e) => setProviderId(e.target.value)}>
            <option value="">All HMOs</option>
            {(providers.data ?? []).map((p) => (
              <option key={p.id} value={p.id}>
                {p.name}
              </option>
            ))}
          </Select>
          <Select label="Status" value={status} onChange={(e) => setStatus(e.target.value as HmoClaimStatus | "")}>
            <option value="">Any status</option>
            {(Object.keys(CLAIM_STATUS) as HmoClaimStatus[]).map((s) => (
              <option key={s} value={s}>
                {CLAIM_STATUS[s].label}
              </option>
            ))}
          </Select>
        </div>
        {!claims.data ? (
          <PageLoader />
        ) : claims.data.length === 0 ? (
          <EmptyState title="No claims yet" text="Split a bill with an HMO on the bill's page, then make the month's claim here." />
        ) : (
          <CaseSheet
            label="Claims"
            template="minmax(0,1fr) 8rem 8rem 8rem"
            head={[{ label: "HMO and month" }, { label: "Status" }, { label: "Claimed", align: "right" }, { label: "Outstanding", align: "right" }]}
          >
            {claims.data.map((c) => (
              <li key={c.id} className={caseRowClass}>
                <div className="min-w-0">
                  <Link href={`/app/hmo/claims/${c.id}`} className="font-bold text-scrub hover:underline">
                    {c.providerName}, {monthLabel(c.month)}
                  </Link>
                  <p className="text-xs text-muted">{plural(c.encounters, "encounter")}</p>
                </div>
                <Badge tone={CLAIM_STATUS[c.status].tone}>{CLAIM_STATUS[c.status].label}</Badge>
                <span className="tnum text-right text-sm">{money(c.totalMinor)}</span>
                <span className="tnum text-right text-sm font-bold">{money(c.outstandingMinor)}</span>
              </li>
            ))}
          </CaseSheet>
        )}
      </section>
    </div>
  );
}

function NewClaim({ providers }: { providers: HmoProviderDto[] }) {
  const router = useRouter();
  const [providerId, setProviderId] = useState("");
  const [month, setMonth] = useState(lagosToday().slice(0, 7));
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const res = await run(() => api<HmoClaimDto>("/api/care/hmo/claims", { method: "POST", body: { hmoProviderId: providerId || null, month } }));
    if (res.ok) router.push(`/app/hmo/claims/${res.data.claim.id}`);
  }

  return (
    <Card className="space-y-3">
      <SectionTitle>Make a claim</SectionTitle>
      <form onSubmit={submit} className="grid gap-3 sm:grid-cols-[minmax(0,1fr)_12rem_auto] sm:items-end">
        <Select label="HMO" value={providerId} onChange={(e) => setProviderId(e.target.value)} error={error?.field("hmoProviderId")}>
          <option value="">Choose an HMO</option>
          {providers.map((p) => (
            <option key={p.id} value={p.id}>
              {p.name}
            </option>
          ))}
        </Select>
        <Input label="Month" type="month" value={month} max={lagosToday().slice(0, 7)} onChange={(e) => setMonth(e.target.value)} error={error?.field("month")} />
        <Button type="submit" loading={busy} disabled={!providerId || !month}>
          Make the claim
        </Button>
      </form>
      <p className="text-xs text-muted">The claim takes every bill split with that HMO in the month that isn&apos;t already on a claim. It starts as a draft you can discard.</p>
      <ErrorBox error={error && !error.field("hmoProviderId") && !error.field("month") ? error : null} />
    </Card>
  );
}
