"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useCare } from "@/lib/care-me";
import { formatDay } from "@/lib/format";
import { canSeeTheatre } from "@/lib/roles";
import { PROCEDURE_STATUS, type ProcedureListItemDto } from "@/lib/types/theatre";
import { lagosTime } from "@/components/check-in";
import { EmergencyReason, useClinicalRead } from "@/components/emergency-reason";
import { ApiErrorView, Badge, Card, EmptyState, NoAccess, PageHeader, PageLoader, buttonClass } from "@/components/ui";

const lagosDate = new Intl.DateTimeFormat("en-CA", { timeZone: "Africa/Lagos" });

/** Wave 4: a patient's theatre procedures (clinical; a logged record open, with an emergency reason when the member isn't caring for them). */
export default function PatientProceduresPage() {
  const { id } = useParams<{ id: string }>();
  const { access } = useCare();
  const allowed = canSeeTheatre(access);
  const list = useClinicalRead<ProcedureListItemDto[]>(allowed ? `/api/care/patients/${encodeURIComponent(id)}/procedures` : null);
  const { gate } = list;

  if (!allowed) return <NoAccess text="Theatre is for doctors, nurses and the medical director." />;
  if (gate.kind === "loading") return <PageLoader />;
  if (gate.kind === "reason") return <EmergencyReason onSubmit={list.submitReason} back={`/app/patients/${id}`} />;
  if (gate.kind === "error") return <ApiErrorView error={gate.error} onRetry={list.reload} />;

  return (
    <div className="space-y-5">
      <PageHeader
        back={`/app/patients/${id}`}
        title="Theatre"
        action={
          !access.readOnly && (
            <Link href="/app/theatre/book" className={buttonClass("primary")}>
              Book a procedure
            </Link>
          )
        }
      />
      {gate.data.length === 0 ? (
        <EmptyState title="No procedures" />
      ) : (
        <Card>
          <ul className="divide-y divide-rule-soft text-sm">
            {gate.data.map((p) => (
              <li key={p.id} className="flex flex-wrap items-center gap-3 py-3">
                <div className="min-w-0 flex-1">
                  <Link href={`/app/theatre/${p.id}`} className="font-bold text-scrub hover:underline">
                    {p.procedureName}
                  </Link>
                  <p className="tnum text-xs text-muted">
                    {formatDay(lagosDate.format(new Date(p.start)))}, {lagosTime(p.start)} in {p.roomName}. Surgeon {p.surgeonName}.
                  </p>
                </div>
                <Badge tone={PROCEDURE_STATUS[p.status].tone}>{PROCEDURE_STATUS[p.status].label}</Badge>
              </li>
            ))}
          </ul>
        </Card>
      )}
    </div>
  );
}
