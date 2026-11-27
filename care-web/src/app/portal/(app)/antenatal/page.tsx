"use client";

import { PortalError } from "@/components/portal-parts";
import { Card, EmptyState, PageHeader, PageLoader } from "@/components/ui";
import { formatDay } from "@/lib/format";
import { portalHref, usePatientApi, usePortal, whose } from "@/lib/portal";
import { useApi } from "@/lib/use-api";
import { PREGNANCY_STATUS, bp, type PortalAntenatalCardDto } from "@/lib/types/maternity";

/** Wave 4: the mother's antenatal card (`GET /api/care-portal/patients/{id}/antenatal`): the visits a doctor has reviewed. */
export default function PortalAntenatalPage() {
  const { patient } = usePortal();
  const cards = useApi<PortalAntenatalCardDto[]>(usePatientApi("/antenatal"));
  return (
    <div className="space-y-4">
      <PageHeader title={whose(patient, "antenatal card")} back={portalHref("/portal/record", patient?.id)} />
      {cards.error && !cards.data && <PortalError error={cards.error} onRetry={cards.reload} />}
      {!cards.data && !cards.error && <PageLoader />}
      {cards.data && cards.data.length === 0 && <EmptyState title="No antenatal visits to show yet" text="Visits appear here once a doctor has reviewed them." />}
      {cards.data?.map((c) => (
        <Card key={c.id} className="space-y-3">
          <p className="text-sm">
            <span className="font-bold text-ink">Expected delivery {formatDay(c.edd)}</span>
            {c.lmp && <span className="text-muted">, last period {formatDay(c.lmp)}</span>}
            <span className="text-muted">. {PREGNANCY_STATUS[c.status].label}.</span>
          </p>
          <ul className="divide-y divide-rule-soft text-sm">
            {c.visits.map((v, i) => (
              <li key={i} className="space-y-1 py-2">
                <p className="tnum">
                  <span className="font-bold">{formatDay(v.visitDate)}</span>, {v.gestation}. Blood pressure {bp(v.systolic, v.diastolic)}
                  {v.foetalHeartRate !== null && `, baby's heart rate ${v.foetalHeartRate}`}
                  {v.fundalHeightCm !== null && `, fundal height ${v.fundalHeightCm} cm`}
                  {v.weightKg !== null && `, weight ${v.weightKg} kg`}
                  {v.urinalysis && `, urine ${v.urinalysis}`}.
                </p>
                {v.flags.length > 0 && <p className="text-arterial">{v.flags.join(", ")}</p>}
                {v.notes && <p className="text-slate-700">{v.notes}</p>}
              </li>
            ))}
          </ul>
        </Card>
      ))}
    </div>
  );
}
