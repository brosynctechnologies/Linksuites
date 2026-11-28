"use client";

import Link from "next/link";
import { useState, type FormEvent } from "react";
import { api, downloadFile } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { formatDay, lagosToday } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { canManageTheatres, canSeeTheatre } from "@/lib/roles";
import { qs, useApi } from "@/lib/use-api";
import { PROCEDURE_STATUS, type TheatreListDto, type TheatreRoomDto } from "@/lib/types/theatre";
import { lagosTime } from "@/components/check-in";
import { ApiErrorView, Badge, Button, Card, EmptyState, ErrorBox, Input, NoAccess, PageHeader, PageLoader, SectionTitle, Wristband, buttonClass, cx, inputClass } from "@/components/ui";

function shiftDay(date: string, days: number): string {
  const d = new Date(`${date}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/**
 * Wave 4: the day's theatre list (clinical staff: doctors, nurses, the director), by theatre and time, with a printable PDF. Reading the list
 * logs a theatre read for each patient on it. Leadership sets up the theatres below.
 */
export default function TheatrePage() {
  const { access } = useCare();
  const today = lagosToday();
  const [date, setDate] = useState(today);
  const clinical = canSeeTheatre(access);
  const list = useApi<TheatreListDto>(clinical ? `/api/care/theatre/list${qs({ date })}` : null);
  const pdf = useAction();

  if (!clinical && !canManageTheatres(access)) return <NoAccess text="Theatre is for doctors, nurses and the clinic's leadership." />;

  return (
    <div className="space-y-5">
      <PageHeader
        title="Theatre"
        subtitle={clinical ? `${formatDay(date)}. Times are Lagos time.` : "Set up the clinic's theatres."}
        action={
          clinical && (
            <div className="flex flex-wrap gap-2">
              <Button
                variant="secondary"
                loading={pdf.busy}
                onClick={() => pdf.run(() => downloadFile(`/api/care/theatre/list.pdf${qs({ date })}`, `theatre-list-${date}.pdf`))}
              >
                Print list
              </Button>
              {!access.readOnly && (
                <Link href="/app/theatre/book" className={buttonClass("primary")}>
                  Book a procedure
                </Link>
              )}
            </div>
          )
        }
      />
      {pdf.error && <ErrorBox error={pdf.error} />}

      {clinical && (
        <>
          <div className="flex flex-wrap items-center gap-1">
            <Button variant="ghost" className="px-2.5" onClick={() => setDate((d) => shiftDay(d, -1))}>
              Previous day
            </Button>
            <label htmlFor="theatre-date" className="sr-only">
              Day
            </label>
            <input id="theatre-date" type="date" className={cx(inputClass, "w-auto")} value={date} onChange={(e) => e.target.value && setDate(e.target.value)} />
            <Button variant="ghost" className="px-2.5" onClick={() => setDate((d) => shiftDay(d, 1))}>
              Next day
            </Button>
          </div>
          {list.error && <ApiErrorView error={list.error} onRetry={list.reload} />}
          {!list.data && !list.error && <PageLoader />}
          {list.data && list.data.procedures.length === 0 && <EmptyState title="No procedures booked this day" />}
          {list.data && list.data.procedures.length > 0 && (
            <Card>
              <ul className="divide-y divide-rule-soft text-sm">
                {list.data.procedures.map((p) => (
                  <li key={p.id} className="flex flex-wrap items-start gap-3 py-3">
                    <div className="tnum w-28 shrink-0 font-bold text-ink">
                      {lagosTime(p.start)}–{lagosTime(p.end)}
                      <p className="text-xs font-normal text-muted">{p.roomName}</p>
                    </div>
                    <div className="min-w-0 flex-1">
                      <Link href={`/app/theatre/${p.id}`} className="font-bold text-scrub hover:underline">
                        {p.procedureName}
                      </Link>
                      <p className="mt-1 flex flex-wrap items-center gap-2">
                        <Wristband number={p.patientNumber} />
                        <span className="text-ink">{p.patientName}</span>
                      </p>
                      <p className="mt-1 text-xs text-muted">
                        Surgeon {p.surgeonName}
                        {p.anaesthetistName && `, anaesthetist ${p.anaesthetistName}`}
                        {p.scrubNurseName && `, scrub nurse ${p.scrubNurseName}`}
                        {p.assistantNames.length > 0 && `, assisted by ${p.assistantNames.join(", ")}`}
                      </p>
                    </div>
                    <div className="text-right">
                      <Badge tone={PROCEDURE_STATUS[p.status].tone}>{PROCEDURE_STATUS[p.status].label}</Badge>
                      <p className="tnum mt-1 text-xs text-muted">
                        Checklist {p.checklistTicked}/{p.checklistTotal}
                      </p>
                    </div>
                  </li>
                ))}
              </ul>
            </Card>
          )}
        </>
      )}

      <Rooms rooms={list.data?.rooms} />
    </div>
  );
}

/** The theatres: names and whether they take bookings. Leadership adds and edits; clinical staff see them. */
function Rooms({ rooms: fromList }: { rooms: TheatreRoomDto[] | undefined }) {
  const { access } = useCare();
  const manage = canManageTheatres(access);
  const own = useApi<TheatreRoomDto[]>(manage ? "/api/care/theatre/rooms" : null);
  const rooms = own.data ?? fromList ?? [];
  const [name, setName] = useState("");
  const add = useAction();
  const edit = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const res = await add.run(() => api<TheatreRoomDto>("/api/care/theatre/rooms", { method: "POST", body: { name } }));
    if (res.ok) {
      setName("");
      own.reload();
    }
  }

  async function toggle(r: TheatreRoomDto) {
    const res = await edit.run(() => api<TheatreRoomDto>(`/api/care/theatre/rooms/${r.id}`, { method: "PUT", body: { name: r.name, active: !r.active } }));
    if (res.ok) own.reload();
  }

  if (!manage && rooms.length === 0) return null;
  return (
    <Card>
      <SectionTitle>Theatres</SectionTitle>
      {rooms.length === 0 ? (
        <p className="text-sm text-muted">No theatres yet.</p>
      ) : (
        <ul className="divide-y divide-rule-soft text-sm">
          {rooms.map((r) => (
            <li key={r.id} className="flex items-center gap-3 py-2">
              <span className={cx("flex-1 font-bold text-ink", !r.active && "text-muted line-through")}>{r.name}</span>
              {!r.active && <Badge>Not taking bookings</Badge>}
              {manage && (
                <Button variant="ghost" className="min-h-9 px-2.5" loading={edit.busy} onClick={() => toggle(r)}>
                  {r.active ? "Stop bookings" : "Take bookings"}
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      {edit.error && <ErrorBox error={edit.error} />}
      {manage && (
        <form onSubmit={submit} className="mt-3 flex flex-wrap items-end gap-2">
          <Input label="New theatre" value={name} maxLength={80} onChange={(e) => setName(e.target.value)} error={add.error?.field("name")} />
          <Button type="submit" loading={add.busy} disabled={!name.trim()}>
            Add
          </Button>
          {add.error && !add.error.field("name") && <ErrorBox error={add.error} />}
        </form>
      )}
    </Card>
  );
}
