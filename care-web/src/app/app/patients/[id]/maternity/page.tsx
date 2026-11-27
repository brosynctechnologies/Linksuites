"use client";

import Link from "next/link";
import { useParams, useRouter } from "next/navigation";
import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { formatDay, lagosToday } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { canSeeMaternity } from "@/lib/roles";
import { PREGNANCY_STATUS, gestationLabel, type AntenatalCardDto, type PregnancySummaryDto } from "@/lib/types/maternity";
import { EmergencyReason, useClinicalRead } from "@/components/emergency-reason";
import { ApiErrorView, Badge, Button, Card, EmptyState, ErrorBox, Input, NoAccess, PageHeader, PageLoader, SectionTitle, Textarea } from "@/components/ui";

/**
 * Wave 4: a patient's pregnancies (doctors, nurses and midwives, the medical director): book a new one from the LMP or the EDD, and open
 * each antenatal card. A logged record open, with an emergency reason when the member isn't caring for her.
 */
export default function PatientMaternityPage() {
  const { id } = useParams<{ id: string }>();
  const router = useRouter();
  const { access } = useCare();
  const allowed = canSeeMaternity(access);
  const list = useClinicalRead<PregnancySummaryDto[]>(allowed ? `/api/care/patients/${encodeURIComponent(id)}/pregnancies` : null);
  const [booking, setBooking] = useState(false);
  const { gate } = list;

  if (!allowed) return <NoAccess text="Maternity is for doctors, nurses and midwives." />;
  if (gate.kind === "loading") return <PageLoader />;
  if (gate.kind === "reason") return <EmergencyReason onSubmit={list.submitReason} back={`/app/patients/${id}`} />;
  if (gate.kind === "error") return <ApiErrorView error={gate.error} onRetry={list.reload} />;
  const pregnancies = gate.data;
  const hasActive = pregnancies.some((p) => p.status === "Active");

  return (
    <div className="space-y-5">
      {list.dialog}
      <PageHeader
        back={`/app/patients/${id}`}
        title="Maternity"
        action={!access.readOnly && !hasActive && !booking && <Button onClick={() => setBooking(true)}>Book a pregnancy</Button>}
      />
      {booking && (
        <BookForm
          send={(body) => list.run((headers) => api<AntenatalCardDto>(`/api/care/patients/${encodeURIComponent(id)}/pregnancies`, { method: "POST", body, headers }))}
          onCancel={() => setBooking(false)}
          onDone={(c) => router.push(`/app/maternity/${c.id}`)}
        />
      )}
      {pregnancies.length === 0 ? (
        <EmptyState title="No pregnancies recorded" />
      ) : (
        <Card>
          <ul className="divide-y divide-rule-soft text-sm">
            {pregnancies.map((p) => (
              <li key={p.id} className="flex flex-wrap items-center gap-3 py-3">
                <div className="min-w-0 flex-1">
                  <Link href={`/app/maternity/${p.id}`} className="font-bold text-scrub hover:underline">
                    EDD {formatDay(p.edd)}
                  </Link>
                  <p className="tnum text-xs text-muted">
                    {p.gestationDays !== null ? `${gestationLabel(p.gestationDays)} today, ` : ""}
                    {p.visits} {p.visits === 1 ? "visit" : "visits"}
                    {p.riskFlags.length > 0 && <span className="text-arterial">, {p.riskFlags.join(", ")}</span>}
                  </p>
                </div>
                <Badge tone={PREGNANCY_STATUS[p.status].tone}>{PREGNANCY_STATUS[p.status].label}</Badge>
              </li>
            ))}
          </ul>
        </Card>
      )}
    </div>
  );
}

function BookForm({ send, onCancel, onDone }: { send: (body: unknown) => Promise<AntenatalCardDto>; onCancel: () => void; onDone: (c: AntenatalCardDto) => void }) {
  const [lmp, setLmp] = useState("");
  const [edd, setEdd] = useState("");
  const [gravida, setGravida] = useState("");
  const [parity, setParity] = useState("");
  const [notes, setNotes] = useState("");
  const { busy, error, run } = useAction();
  async function submit(e: FormEvent) {
    e.preventDefault();
    const n = (s: string) => (s.trim() === "" ? null : Number(s));
    const res = await run(() => send({ lmp: lmp || null, edd: edd || null, gravida: n(gravida), parity: n(parity), notes }));
    if (res.ok) onDone(res.data);
  }
  return (
    <Card className="space-y-3">
      <SectionTitle>Book a pregnancy</SectionTitle>
      <form onSubmit={submit} className="space-y-3">
        <div className="grid gap-3 sm:grid-cols-4">
          <Input label="LMP" type="date" max={lagosToday()} value={lmp} onChange={(e) => setLmp(e.target.value)} error={error?.field("lmp")} />
          <Input label="EDD" type="date" value={edd} onChange={(e) => setEdd(e.target.value)} error={error?.field("edd")} hint="From the LMP when left empty." />
          <Input label="Gravida" inputMode="numeric" value={gravida} onChange={(e) => setGravida(e.target.value)} error={error?.field("gravida")} />
          <Input label="Parity" inputMode="numeric" value={parity} onChange={(e) => setParity(e.target.value)} error={error?.field("parity")} />
        </div>
        <Textarea label="Booking notes" rows={3} maxLength={4000} value={notes} onChange={(e) => setNotes(e.target.value)} error={error?.field("notes")} hint="Risk factors, previous births." />
        <ErrorBox error={error && !["lmp", "edd", "gravida", "parity", "notes"].some((f) => error.field(f)) ? error : null} />
        <div className="flex gap-2">
          <Button type="submit" loading={busy} disabled={!lmp && !edd}>
            Book
          </Button>
          <Button variant="ghost" onClick={onCancel}>
            Cancel
          </Button>
        </div>
      </form>
    </Card>
  );
}
