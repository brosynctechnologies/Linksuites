"use client";

import { downloadFile } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { formatStamp, money } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { useApi } from "@/lib/use-api";
import type { HmoDebtorsReportDto } from "@/lib/types/hmo";
import { ApiErrorView, Button, CaseSheet, EmptyState, ErrorBox, NoAccess, PageHeader, PageLoader, caseRowClass } from "@/components/ui";

/**
 * Wave 4: what each HMO owes: open claims (submitted or partly paid) with what was claimed, paid and is outstanding, drafts not yet sent,
 * and the HMO portion of bills not yet on a claim. Money only. The cashier and the medical director (the support view reads).
 */
export default function HmoDebtorsPage() {
  const { access } = useCare();
  const allowed = access.isDirector || access.isCashier;
  const report = useApi<HmoDebtorsReportDto>(allowed ? "/api/care/hmo/debtors" : null);
  const csv = useAction();

  if (!allowed) return <NoAccess text="The HMO debtors report is for the cashier and the medical director." />;
  if (report.error && !report.data) return <ApiErrorView error={report.error} onRetry={report.reload} />;
  if (!report.data) return <PageLoader />;
  const r = report.data;

  return (
    <div className="space-y-5">
      <PageHeader
        title="HMO debtors"
        subtitle={`Outstanding ${money(r.outstandingMinor)}, in drafts ${money(r.draftMinor)}, not yet claimed ${money(r.unclaimedMinor)}.`}
        action={
          <Button variant="secondary" loading={csv.busy} onClick={() => csv.run(() => downloadFile("/api/care/hmo/debtors.csv", "hmo-debtors.csv"))}>
            Download CSV
          </Button>
        }
      />
      <ErrorBox error={csv.error} />
      {r.providers.length === 0 ? (
        <EmptyState title="No HMO owes the clinic anything" />
      ) : (
        <CaseSheet
          label="HMO debtors"
          template="minmax(0,1fr) 7rem 7rem 7rem 7rem"
          head={[{ label: "HMO" }, { label: "Claimed", align: "right" }, { label: "Paid", align: "right" }, { label: "Outstanding", align: "right" }, { label: "Not claimed", align: "right" }]}
        >
          {r.providers.map((p) => (
            <li key={p.providerId} className={caseRowClass}>
              <div className="min-w-0">
                <p className="font-bold text-ink">{p.providerName}</p>
                <p className="text-xs text-muted">
                  {p.openClaims} open {p.openClaims === 1 ? "claim" : "claims"}
                  {p.oldestSubmittedAt && `, oldest sent ${formatStamp(p.oldestSubmittedAt)}`}
                  {p.draftMinor > 0 && `, ${money(p.draftMinor)} in drafts`}
                </p>
              </div>
              <span className="tnum text-right text-sm">{money(p.claimedMinor)}</span>
              <span className="tnum text-right text-sm">{money(p.paidMinor)}</span>
              <span className="tnum text-right text-sm font-bold">{money(p.outstandingMinor)}</span>
              <span className="tnum text-right text-sm">{money(p.unclaimedMinor)}</span>
            </li>
          ))}
        </CaseSheet>
      )}
    </div>
  );
}
