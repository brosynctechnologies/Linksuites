"use client";

import { ApiErrorView, Badge, EmptyState, PageHeader, PageLoader, RuledSheet } from "@/components/ui";
import { formatDay } from "@/lib/format";
import { useApi } from "@/lib/use-api";
import type { ChildLibraryLoanDto } from "@/lib/types/operations";
import { ChildGate, money, useChild, useChildPath } from "../_shared";

export default function ParentLibraryPage() {
  return (
    <ChildGate>
      <Library />
    </ChildGate>
  );
}

function Library() {
  const { child } = useChild();
  const { data, error, reload } = useApi<ChildLibraryLoanDto[]>(useChildPath("/library"));
  return (
    <div className="space-y-5">
      <PageHeader title="Library" subtitle={child ? `Books ${child.name} has borrowed from the school library` : undefined} />
      {error && <ApiErrorView error={error} onRetry={reload} />}
      {!data && !error && <PageLoader />}
      {data && data.length === 0 && <EmptyState title="No library books" text="Books your child borrows from the school library show here." />}
      {data && data.length > 0 && (
        <RuledSheet label="Library books">
          {data.map((l, i) => (
            <li key={i} className="ruled-pad py-3">
              <p className="font-bold break-words text-ink">{l.title}</p>
              {l.author && <p className="text-sm text-muted">{l.author}</p>}
              <p className="tnum mt-1 flex flex-wrap items-center gap-2 text-sm">
                {l.returnedOn ? (
                  <span>Returned {formatDay(l.returnedOn)}</span>
                ) : (
                  <span>Due back {formatDay(l.dueOn)}</span>
                )}
                {!l.returnedOn && l.daysOverdue > 0 && (
                  <Badge tone="brick">
                    Overdue by {l.daysOverdue} {l.daysOverdue === 1 ? "day" : "days"}
                  </Badge>
                )}
                {l.fineMinor ? (
                  <span className="text-muted">
                    Fine {money(l.fineMinor)}
                    {l.fineNote ? `: ${l.fineNote}` : ""} (on the fee invoice)
                  </span>
                ) : null}
              </p>
            </li>
          ))}
        </RuledSheet>
      )}
    </div>
  );
}
