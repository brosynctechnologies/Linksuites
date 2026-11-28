"use client";

import { useRouter } from "next/navigation";
import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { lagosToday, money } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { canSeeTheatre } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import type { PatientSummaryDto, PriceItemDto } from "@/lib/types";
import type { ProcedureDto, TheatreRoomDto, TheatreStaffDto } from "@/lib/types/theatre";
import { PatientPicker } from "@/components/patient-picker";
import { ApiErrorView, Button, Card, Checkbox, ErrorBox, Input, NoAccess, Notice, PageHeader, PageLoader, Select, Wristband } from "@/components/ui";

const FIELDS = ["roomId", "procedureName", "start", "end", "surgeonUserId", "anaesthetistUserId", "scrubNurseUserId", "assistantUserIds", "priceItemIds"];

/** A Lagos wall-clock date and time as an instant with the +01:00 offset. */
function lagosInstant(date: string, time: string): string {
  return `${date}T${time}:00+01:00`;
}

/**
 * Wave 4: book a procedure (clinical staff). The room and the surgeon can't be double-booked; the team joins the patient's care. The
 * procedure's charges go on the patient's admission or open visit bill when it is completed.
 */
export default function BookProcedurePage() {
  const router = useRouter();
  const { access } = useCare();
  const allowed = canSeeTheatre(access) && !access.readOnly;
  const rooms = useApi<TheatreRoomDto[]>(allowed ? "/api/care/theatre/rooms" : null);
  const staff = useApi<TheatreStaffDto[]>(allowed ? "/api/care/theatre/staff" : null);
  const prices = useApi<PriceItemDto[]>(allowed ? "/api/care/price-list" : null);
  const [patient, setPatient] = useState<PatientSummaryDto | null>(null);
  const [roomId, setRoomId] = useState("");
  const [procedureName, setProcedureName] = useState("");
  const [date, setDate] = useState(lagosToday());
  const [from, setFrom] = useState("09:00");
  const [to, setTo] = useState("10:00");
  const [surgeon, setSurgeon] = useState("");
  const [anaesthetist, setAnaesthetist] = useState("");
  const [scrubNurse, setScrubNurse] = useState("");
  const [assistants, setAssistants] = useState<string[]>([]);
  const [charges, setCharges] = useState<string[]>([]);
  const [reason, setReason] = useState("");
  const [needReason, setNeedReason] = useState(false);
  const { busy, error, run } = useAction();

  if (!allowed) return <NoAccess text="Booking theatre is for doctors, nurses and the medical director." />;
  if (rooms.error || staff.error || prices.error) return <ApiErrorView error={(rooms.error ?? staff.error ?? prices.error)!} onRetry={() => { rooms.reload(); staff.reload(); prices.reload(); }} />;
  if (!rooms.data || !staff.data || !prices.data) return <PageLoader />;
  const activeRooms = rooms.data.filter((r) => r.active);
  const doctors = staff.data.filter((s) => s.clinicalRole === "Doctor");
  const procedures = prices.data.filter((p) => p.active && p.category === "Procedure");

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!patient) return;
    const headers: Record<string, string> = needReason && reason.trim() ? { "X-Care-Reason": encodeURIComponent(reason.trim()) } : {};
    const res = await run(() =>
      api<ProcedureDto>("/api/care/theatre/procedures", {
        method: "POST",
        headers,
        body: {
          patientId: patient.id, roomId: roomId || null, procedureName, start: lagosInstant(date, from), end: lagosInstant(date, to),
          surgeonUserId: surgeon || null, anaesthetistUserId: anaesthetist || null, scrubNurseUserId: scrubNurse || null,
          assistantUserIds: assistants, priceItemIds: charges,
        },
      }),
    );
    if (res.ok) router.push(`/app/theatre/${res.data.id}`);
    else if (res.error.code === "emergency_reason_required") setNeedReason(true);
  }

  const toggle = (list: string[], set: (v: string[]) => void, id: string, on: boolean) => set(on ? [...list, id] : list.filter((x) => x !== id));

  return (
    <div className="space-y-5">
      <PageHeader back="/app/theatre" title="Book a procedure" />
      <form onSubmit={submit} className="space-y-4">
        <Card className="space-y-4">
          {patient ? (
            <div className="flex flex-wrap items-center gap-2 rounded-control border border-scrub-line bg-scrub-wash px-3 py-2.5 text-sm">
              <Wristband number={patient.number} />
              <span className="font-bold text-ink">{patient.fullName}</span>
              <Button variant="ghost" className="ml-auto min-h-9 px-2.5" onClick={() => setPatient(null)}>
                Change
              </Button>
            </div>
          ) : (
            <PatientPicker onPick={setPatient} />
          )}
          <Input label="Planned procedure" maxLength={300} value={procedureName} onChange={(e) => setProcedureName(e.target.value)} error={error?.field("procedureName")} />
          <div className="grid gap-3 sm:grid-cols-4">
            <Select label="Theatre" value={roomId} onChange={(e) => setRoomId(e.target.value)} error={error?.field("roomId")}>
              <option value="">Choose…</option>
              {activeRooms.map((r) => (
                <option key={r.id} value={r.id}>
                  {r.name}
                </option>
              ))}
            </Select>
            <Input label="Day" type="date" min={lagosToday()} value={date} onChange={(e) => setDate(e.target.value)} error={error?.field("start")} />
            <Input label="From" type="time" value={from} onChange={(e) => setFrom(e.target.value)} />
            <Input label="To" type="time" value={to} onChange={(e) => setTo(e.target.value)} error={error?.field("end")} />
          </div>
          {activeRooms.length === 0 && <Notice tone="warning">No theatre takes bookings yet. Leadership adds theatres on the Theatre page.</Notice>}
        </Card>

        <Card className="space-y-4">
          <div className="grid gap-3 sm:grid-cols-3">
            <Select label="Surgeon" value={surgeon} onChange={(e) => setSurgeon(e.target.value)} error={error?.field("surgeonUserId")}>
              <option value="">Choose…</option>
              {doctors.map((d) => (
                <option key={d.userId} value={d.userId}>
                  {d.name}
                </option>
              ))}
            </Select>
            <Select label="Anaesthetist" value={anaesthetist} onChange={(e) => setAnaesthetist(e.target.value)} error={error?.field("anaesthetistUserId")}>
              <option value="">None</option>
              {staff.data.map((d) => (
                <option key={d.userId} value={d.userId}>
                  {d.name}
                </option>
              ))}
            </Select>
            <Select label="Scrub nurse" value={scrubNurse} onChange={(e) => setScrubNurse(e.target.value)} error={error?.field("scrubNurseUserId")}>
              <option value="">None</option>
              {staff.data.map((d) => (
                <option key={d.userId} value={d.userId}>
                  {d.name}
                </option>
              ))}
            </Select>
          </div>
          <fieldset>
            <legend className="mb-2 text-sm font-medium text-slate-700">Assistants</legend>
            <div className="grid gap-2 sm:grid-cols-3">
              {staff.data
                .filter((s) => s.userId !== surgeon)
                .map((s) => (
                  <Checkbox key={s.userId} label={s.name} checked={assistants.includes(s.userId)} onChange={(on) => toggle(assistants, setAssistants, s.userId, on)} />
                ))}
            </div>
            {error?.field("assistantUserIds") && <p className="mt-1 text-xs text-arterial">{error.field("assistantUserIds")}</p>}
          </fieldset>
        </Card>

        <Card>
          <fieldset>
            <legend className="mb-2 text-sm font-medium text-slate-700">Charges (added to the bill when the procedure is completed)</legend>
            {procedures.length === 0 ? (
              <p className="text-sm text-muted">No Procedure items on the price list.</p>
            ) : (
              <div className="grid gap-2 sm:grid-cols-2">
                {procedures.map((p) => (
                  <Checkbox key={p.id} label={`${p.name} (${money(p.priceMinor)})`} checked={charges.includes(p.id)} onChange={(on) => toggle(charges, setCharges, p.id, on)} />
                ))}
              </div>
            )}
            {error?.field("priceItemIds") && <p className="mt-1 text-xs text-arterial">{error.field("priceItemIds")}</p>}
          </fieldset>
        </Card>

        {needReason && (
          <Card className="space-y-2">
            <Notice tone="warning">You aren&apos;t caring for this patient. Give a reason to open the record; the medical director is told.</Notice>
            <Input label="Reason" maxLength={300} value={reason} onChange={(e) => setReason(e.target.value)} />
          </Card>
        )}
        <ErrorBox error={error && !FIELDS.some((f) => error.field(f)) && error.code !== "emergency_reason_required" ? error : null} />
        <div className="flex gap-2">
          <Button type="submit" loading={busy} disabled={!patient || !procedureName.trim() || (needReason && !reason.trim())}>
            Book
          </Button>
        </div>
      </form>
    </div>
  );
}
