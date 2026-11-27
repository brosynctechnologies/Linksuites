"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useState, type FormEvent, type ReactNode } from "react";
import { api } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { formatDay, formatStamp, lagosToday } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { canReviewResults, canSeeMaternity } from "@/lib/roles";
import {
  BABY_OUTCOMES,
  DELIVERY_MODES,
  PREGNANCY_STATUS,
  bp,
  type AntenatalCardDto,
  type BabyOutcome,
  type DeliveryMode,
} from "@/lib/types/maternity";
import { EmergencyReason, useClinicalRead } from "@/components/emergency-reason";
import { ApiErrorView, Badge, Button, Card, ErrorBox, Input, NoAccess, PageHeader, PageLoader, SectionTitle, Select, Textarea, Wristband, cx } from "@/components/ui";

/**
 * Wave 4: the antenatal card (doctors, nurses and midwives, the medical director). The pregnancy, each antenatal visit with gestation, fundal
 * height, foetal heart rate, blood pressure, weight, urinalysis and risk flags, then the delivery and postnatal checks. A doctor reviews each
 * visit before the mother's portal shows it. Opening the card is a logged record open (an emergency reason when not caring for her).
 */
export default function AntenatalCardPage() {
  const { id } = useParams<{ id: string }>();
  const { access } = useCare();
  const allowed = canSeeMaternity(access);
  const card = useClinicalRead<AntenatalCardDto>(allowed ? `/api/care/pregnancies/${encodeURIComponent(id)}` : null);
  const review = useAction();
  const [form, setForm] = useState<"visit" | "delivery" | "postnatal" | "end" | null>(null);
  const { gate } = card;

  if (!allowed) return <NoAccess text="The antenatal card is for doctors, nurses and midwives." />;
  if (gate.kind === "loading") return <PageLoader />;
  if (gate.kind === "reason") return <EmergencyReason onSubmit={card.submitReason} />;
  if (gate.kind === "error") return <ApiErrorView error={gate.error} onRetry={card.reload} />;
  const c = gate.data;
  const write = !access.readOnly;
  const active = c.status === "Active";
  const st = PREGNANCY_STATUS[c.status];

  function done(next: AntenatalCardDto) {
    card.setData(() => next);
    setForm(null);
  }
  async function reviewVisit(visitId: string) {
    const res = await review.run(() => card.run((headers) => api<AntenatalCardDto>(`/api/care/antenatal-visits/${visitId}/review`, { method: "POST", headers })));
    if (res.ok) card.setData(() => res.data);
  }
  const post = (path: string, body: unknown) => card.run((headers) => api<AntenatalCardDto>(`/api/care/pregnancies/${c.id}/${path}`, { method: "POST", body, headers }));

  return (
    <div className="space-y-5">
      {card.dialog}
      <PageHeader
        back={`/app/patients/${c.patientId}`}
        title={
          <span className="flex flex-wrap items-center gap-3">
            Antenatal card <Badge tone={st.tone}>{st.label}</Badge>
          </span>
        }
        subtitle={
          <span className="flex flex-wrap items-center gap-x-3 gap-y-1">
            <Wristband number={c.patientNumber} />
            <Link href={`/app/patients/${c.patientId}`} className="font-bold text-ink hover:underline">
              {c.patientName}
            </Link>
            <span>{c.ageYears} years</span>
          </span>
        }
      />

      {c.riskFlags.length > 0 && (
        <Card className="border-l-[3px] border-l-arterial">
          <p className="font-bold text-arterial-dark">Risk flags</p>
          <p className="text-sm">{c.riskFlags.join(", ")}</p>
        </Card>
      )}

      <Card>
        <dl className="tnum grid gap-x-6 gap-y-2 text-sm sm:grid-cols-[10rem_minmax(0,1fr)]">
          <dt className="text-muted">Gestation today</dt>
          <dd className="font-bold text-ink">{c.gestation ?? "–"}</dd>
          <dt className="text-muted">LMP</dt>
          <dd>{c.lmp ? formatDay(c.lmp) : "Not known"}</dd>
          <dt className="text-muted">EDD</dt>
          <dd>{formatDay(c.edd)}</dd>
          <dt className="text-muted">Gravida / parity</dt>
          <dd>
            G{c.gravida ?? "?"} P{c.parity ?? "?"}
          </dd>
          <dt className="text-muted">Booked</dt>
          <dd>
            {formatStamp(c.bookedAt)} by {c.bookedByName}
          </dd>
          {c.notes && (
            <>
              <dt className="text-muted">Booking notes</dt>
              <dd className="whitespace-pre-line">{c.notes}</dd>
            </>
          )}
          {c.endReason && (
            <>
              <dt className="text-muted">Ended</dt>
              <dd className="whitespace-pre-line">{c.endReason}</dd>
            </>
          )}
        </dl>
        {write && (
          <div className="mt-4 flex flex-wrap gap-2">
            {active && <Button onClick={() => setForm("visit")}>Record a visit</Button>}
            {active && (
              <Button variant="secondary" onClick={() => setForm("delivery")}>
                Record the delivery
              </Button>
            )}
            {c.status === "Delivered" && <Button onClick={() => setForm("postnatal")}>Postnatal check</Button>}
            {active && (
              <Button variant="ghost" onClick={() => setForm("end")}>
                End without delivery
              </Button>
            )}
          </div>
        )}
      </Card>

      {form === "visit" && <VisitForm send={(b) => post("antenatal-visits", b)} onDone={done} onCancel={() => setForm(null)} />}
      {form === "delivery" && <DeliveryForm send={(b) => post("delivery", b)} onDone={done} onCancel={() => setForm(null)} />}
      {form === "postnatal" && <PostnatalForm send={(b) => post("postnatal-checks", b)} onDone={done} onCancel={() => setForm(null)} />}
      {form === "end" && <EndForm send={(b) => post("end", b)} onDone={done} onCancel={() => setForm(null)} />}

      <Card className="space-y-3">
        <SectionTitle>Antenatal visits</SectionTitle>
        {c.visits.length === 0 ? (
          <p className="text-sm text-muted">No visits yet.</p>
        ) : (
          <div className="-mx-4 overflow-x-auto px-4">
            <table className="tnum w-full min-w-[42rem] text-left text-sm">
              <thead className="text-xs text-muted">
                <tr>
                  <th className="py-1 pr-3">Date</th>
                  <th className="pr-3">Gestation</th>
                  <th className="pr-3">Fundal ht (cm)</th>
                  <th className="pr-3">FHR</th>
                  <th className="pr-3">BP</th>
                  <th className="pr-3">Weight (kg)</th>
                  <th className="pr-3">Urine</th>
                  <th>Review</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-rule-soft align-top">
                {c.visits.map((v) => (
                  <tr key={v.id}>
                    <td className="py-2 pr-3">{formatDay(v.visitDate)}</td>
                    <td className="pr-3">{v.gestation}</td>
                    <td className="pr-3">{v.fundalHeightCm ?? "–"}</td>
                    <td className={cx("pr-3", v.flags.some((f) => f.startsWith("Foetal")) && "font-bold text-arterial")}>{v.foetalHeartRate ?? "–"}</td>
                    <td className={cx("pr-3", v.flags.some((f) => f.includes("blood pressure")) && "font-bold text-arterial")}>{bp(v.systolic, v.diastolic)}</td>
                    <td className="pr-3">{v.weightKg ?? "–"}</td>
                    <td className="pr-3">{v.urinalysis ?? "–"}</td>
                    <td>
                      {v.reviewedAt ? (
                        <span className="text-xs text-muted">{v.reviewedByName}</span>
                      ) : write && canReviewResults(access) ? (
                        <Button variant="ghost" className="min-h-9 px-2.5" loading={review.busy} onClick={() => reviewVisit(v.id)}>
                          Review
                        </Button>
                      ) : (
                        <Badge tone="iodine">Waiting</Badge>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
            <ul className="mt-2 space-y-1 text-sm">
              {c.visits
                .filter((v) => v.notes || v.flags.length > 0)
                .map((v) => (
                  <li key={v.id}>
                    <span className="font-bold">{formatDay(v.visitDate)}:</span> {v.flags.length > 0 && <span className="text-arterial">{v.flags.join(", ")}. </span>}
                    {v.notes} <span className="text-xs text-muted">({v.recordedByName})</span>
                  </li>
                ))}
            </ul>
          </div>
        )}
        <ErrorBox error={review.error} />
        <p className="text-xs text-muted">The mother&apos;s portal shows a visit once a doctor has reviewed it.</p>
      </Card>

      {c.delivery && (
        <Card className="space-y-2 text-sm">
          <SectionTitle>Delivery</SectionTitle>
          <p>
            {formatStamp(c.delivery.deliveredAt)} at {c.delivery.gestation}, {DELIVERY_MODES.find((m) => m.value === c.delivery!.mode)?.label.toLowerCase()}. Recorded by{" "}
            {c.delivery.recordedByName}.
          </p>
          <ul className="tnum space-y-1">
            {c.delivery.babies.map((b, i) => (
              <li key={i}>
                Baby {i + 1}: {b.sex.toLowerCase()}, {b.weightGrams ? `${b.weightGrams} g` : "weight not recorded"}, Apgar {b.apgar1 ?? "–"}/{b.apgar5 ?? "–"},{" "}
                {BABY_OUTCOMES.find((o) => o.value === b.outcome)?.label.toLowerCase()}
              </li>
            ))}
          </ul>
          {c.delivery.motherCondition && <p>Mother: {c.delivery.motherCondition}</p>}
          {c.delivery.notes && <p className="whitespace-pre-line">{c.delivery.notes}</p>}
        </Card>
      )}

      {c.postnatalChecks.length > 0 && (
        <Card className="space-y-2 text-sm">
          <SectionTitle>Postnatal checks</SectionTitle>
          <ul className="divide-y divide-rule-soft">
            {c.postnatalChecks.map((p) => (
              <li key={p.id} className="space-y-1 py-2">
                <p className="tnum">
                  <span className="font-bold">{formatDay(p.checkDate)}</span> (day {p.daysAfterDelivery}): BP {bp(p.systolic, p.diastolic)}, temperature{" "}
                  {p.temperatureC ?? "–"} °C {p.flags.length > 0 && <span className="font-bold text-arterial">{p.flags.join(", ")}</span>}
                </p>
                {p.motherNotes && <p>Mother: {p.motherNotes}</p>}
                {p.babyNotes && <p>Baby: {p.babyNotes}</p>}
              </li>
            ))}
          </ul>
        </Card>
      )}
    </div>
  );
}

type Send = (body: unknown) => Promise<AntenatalCardDto>;
const num = (s: string) => (s.trim() === "" ? null : Number(s));

function FormCard({ title, children, onSubmit }: { title: string; children: ReactNode; onSubmit: (e: FormEvent) => void }) {
  return (
    <Card className="space-y-3">
      <SectionTitle>{title}</SectionTitle>
      <form onSubmit={onSubmit} className="space-y-3">
        {children}
      </form>
    </Card>
  );
}

function Actions({ busy, onCancel, label }: { busy: boolean; onCancel: () => void; label: string }) {
  return (
    <div className="flex gap-2">
      <Button type="submit" loading={busy}>
        {label}
      </Button>
      <Button variant="ghost" onClick={onCancel}>
        Cancel
      </Button>
    </div>
  );
}

function VisitForm({ send, onDone, onCancel }: { send: Send; onDone: (c: AntenatalCardDto) => void; onCancel: () => void }) {
  const [v, setV] = useState({ visitDate: lagosToday(), fundalHeightCm: "", foetalHeartRate: "", systolic: "", diastolic: "", weightKg: "", urinalysis: "", notes: "" });
  const { busy, error, run } = useAction();
  const set = (k: keyof typeof v) => (e: { target: { value: string } }) => setV((s) => ({ ...s, [k]: e.target.value }));
  async function submit(e: FormEvent) {
    e.preventDefault();
    const res = await run(() =>
      send({
        visitDate: v.visitDate,
        fundalHeightCm: num(v.fundalHeightCm),
        foetalHeartRate: num(v.foetalHeartRate),
        systolic: num(v.systolic),
        diastolic: num(v.diastolic),
        weightKg: num(v.weightKg),
        urinalysis: v.urinalysis,
        notes: v.notes,
      }),
    );
    if (res.ok) onDone(res.data);
  }
  return (
    <FormCard title="Antenatal visit" onSubmit={submit}>
      <div className="grid gap-3 sm:grid-cols-3">
        <Input label="Date" type="date" max={lagosToday()} value={v.visitDate} onChange={set("visitDate")} error={error?.field("visitDate")} />
        <Input label="Fundal height (cm)" inputMode="decimal" value={v.fundalHeightCm} onChange={set("fundalHeightCm")} error={error?.field("fundalHeightCm")} />
        <Input label="Foetal heart rate" inputMode="numeric" value={v.foetalHeartRate} onChange={set("foetalHeartRate")} error={error?.field("foetalHeartRate")} />
        <Input label="Systolic" inputMode="numeric" value={v.systolic} onChange={set("systolic")} error={error?.field("systolic")} />
        <Input label="Diastolic" inputMode="numeric" value={v.diastolic} onChange={set("diastolic")} error={error?.field("diastolic")} />
        <Input label="Weight (kg)" inputMode="decimal" value={v.weightKg} onChange={set("weightKg")} error={error?.field("weightKg")} />
      </div>
      <Input label="Urinalysis" maxLength={200} value={v.urinalysis} onChange={set("urinalysis")} error={error?.field("urinalysis")} hint="Such as protein +, glucose nil." />
      <Textarea label="Notes" rows={3} maxLength={4000} value={v.notes} onChange={set("notes")} error={error?.field("notes")} />
      <p className="text-xs text-muted">Blood pressure of 140/90 or more, or a foetal heart rate outside 110–160, is flagged and the doctor caring for her is told.</p>
      <ErrorBox error={error && !Object.keys(v).some((f) => error.field(f)) ? error : null} />
      <Actions busy={busy} onCancel={onCancel} label="Save the visit" />
    </FormCard>
  );
}

interface BabyForm {
  sex: "Female" | "Male";
  weightGrams: string;
  apgar1: string;
  apgar5: string;
  outcome: BabyOutcome;
}

function DeliveryForm({ send, onDone, onCancel }: { send: Send; onDone: (c: AntenatalCardDto) => void; onCancel: () => void }) {
  const [at, setAt] = useState("");
  const [mode, setMode] = useState<DeliveryMode>("Vaginal");
  const [babies, setBabies] = useState<BabyForm[]>([{ sex: "Female", weightGrams: "", apgar1: "", apgar5: "", outcome: "LiveBirth" }]);
  const [motherCondition, setMotherCondition] = useState("");
  const [notes, setNotes] = useState("");
  const { busy, error, run } = useAction();
  const setBaby = (i: number, patch: Partial<BabyForm>) => setBabies((list) => list.map((b, j) => (j === i ? { ...b, ...patch } : b)));
  async function submit(e: FormEvent) {
    e.preventDefault();
    const res = await run(() =>
      send({
        deliveredAt: at ? new Date(at).toISOString() : null,
        mode,
        motherCondition,
        notes,
        babies: babies.map((b) => ({ sex: b.sex, weightGrams: num(b.weightGrams), apgar1: num(b.apgar1), apgar5: num(b.apgar5), outcome: b.outcome })),
      }),
    );
    if (res.ok) onDone(res.data);
  }
  return (
    <FormCard title="Delivery" onSubmit={submit}>
      <div className="grid gap-3 sm:grid-cols-2">
        <Input label="Date and time" type="datetime-local" value={at} onChange={(e) => setAt(e.target.value)} error={error?.field("deliveredAt")} />
        <Select label="Mode" value={mode} onChange={(e) => setMode(e.target.value as DeliveryMode)} error={error?.field("mode")}>
          {DELIVERY_MODES.map((m) => (
            <option key={m.value} value={m.value}>
              {m.label}
            </option>
          ))}
        </Select>
      </div>
      {babies.map((b, i) => (
        <div key={i} className="grid gap-3 rounded-control border border-rule p-3 sm:grid-cols-5">
          <Select label={`Baby ${i + 1} sex`} value={b.sex} onChange={(e) => setBaby(i, { sex: e.target.value as "Female" | "Male" })}>
            <option value="Female">Female</option>
            <option value="Male">Male</option>
          </Select>
          <Input label="Weight (g)" inputMode="numeric" value={b.weightGrams} onChange={(e) => setBaby(i, { weightGrams: e.target.value })} />
          <Input label="Apgar 1 min" inputMode="numeric" value={b.apgar1} onChange={(e) => setBaby(i, { apgar1: e.target.value })} />
          <Input label="Apgar 5 min" inputMode="numeric" value={b.apgar5} onChange={(e) => setBaby(i, { apgar5: e.target.value })} />
          <Select label="Outcome" value={b.outcome} onChange={(e) => setBaby(i, { outcome: e.target.value as BabyOutcome })}>
            {BABY_OUTCOMES.map((o) => (
              <option key={o.value} value={o.value}>
                {o.label}
              </option>
            ))}
          </Select>
        </div>
      ))}
      {babies.length < 6 && (
        <Button variant="ghost" onClick={() => setBabies((l) => [...l, { sex: "Female", weightGrams: "", apgar1: "", apgar5: "", outcome: "LiveBirth" }])}>
          Add another baby
        </Button>
      )}
      {error?.field("babies") && <p className="text-sm text-arterial">{error.field("babies")}</p>}
      <Input label="Mother's condition" maxLength={4000} value={motherCondition} onChange={(e) => setMotherCondition(e.target.value)} error={error?.field("motherCondition")} />
      <Textarea label="Notes" rows={3} maxLength={4000} value={notes} onChange={(e) => setNotes(e.target.value)} error={error?.field("notes")} />
      <ErrorBox error={error && !["deliveredAt", "mode", "babies", "motherCondition", "notes"].some((f) => error.field(f)) ? error : null} />
      <Actions busy={busy} onCancel={onCancel} label="Save the delivery" />
    </FormCard>
  );
}

function PostnatalForm({ send, onDone, onCancel }: { send: Send; onDone: (c: AntenatalCardDto) => void; onCancel: () => void }) {
  const [v, setV] = useState({ checkDate: lagosToday(), systolic: "", diastolic: "", temperatureC: "", motherNotes: "", babyNotes: "" });
  const { busy, error, run } = useAction();
  const set = (k: keyof typeof v) => (e: { target: { value: string } }) => setV((s) => ({ ...s, [k]: e.target.value }));
  async function submit(e: FormEvent) {
    e.preventDefault();
    const res = await run(() =>
      send({ checkDate: v.checkDate, systolic: num(v.systolic), diastolic: num(v.diastolic), temperatureC: num(v.temperatureC), motherNotes: v.motherNotes, babyNotes: v.babyNotes }),
    );
    if (res.ok) onDone(res.data);
  }
  return (
    <FormCard title="Postnatal check" onSubmit={submit}>
      <div className="grid gap-3 sm:grid-cols-4">
        <Input label="Date" type="date" max={lagosToday()} value={v.checkDate} onChange={set("checkDate")} error={error?.field("checkDate")} />
        <Input label="Systolic" inputMode="numeric" value={v.systolic} onChange={set("systolic")} error={error?.field("systolic")} />
        <Input label="Diastolic" inputMode="numeric" value={v.diastolic} onChange={set("diastolic")} error={error?.field("diastolic")} />
        <Input label="Temperature (°C)" inputMode="decimal" value={v.temperatureC} onChange={set("temperatureC")} error={error?.field("temperatureC")} />
      </div>
      <Textarea label="Mother" rows={2} maxLength={4000} value={v.motherNotes} onChange={set("motherNotes")} error={error?.field("motherNotes")} />
      <Textarea label="Baby" rows={2} maxLength={4000} value={v.babyNotes} onChange={set("babyNotes")} error={error?.field("babyNotes")} />
      <ErrorBox error={error && !Object.keys(v).some((f) => error.field(f)) ? error : null} />
      <Actions busy={busy} onCancel={onCancel} label="Save the check" />
    </FormCard>
  );
}

function EndForm({ send, onDone, onCancel }: { send: Send; onDone: (c: AntenatalCardDto) => void; onCancel: () => void }) {
  const [reason, setReason] = useState("");
  const { busy, error, run } = useAction();
  async function submit(e: FormEvent) {
    e.preventDefault();
    const res = await run(() => send({ reason }));
    if (res.ok) onDone(res.data);
  }
  return (
    <FormCard title="End the pregnancy without a delivery here" onSubmit={submit}>
      <Textarea label="Reason" rows={2} maxLength={1000} required value={reason} onChange={(e) => setReason(e.target.value)} error={error?.field("reason")} hint="Such as a miscarriage, or care moved to another hospital." />
      <ErrorBox error={error && !error.field("reason") ? error : null} />
      <Actions busy={busy} onCancel={onCancel} label="End it" />
    </FormCard>
  );
}
