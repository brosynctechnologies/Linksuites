"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useAuth } from "@/lib/auth";
import { formatStamp } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { can } from "@/lib/roles";
import { qs, useApi } from "@/lib/use-api";
import { useDebounced } from "@/lib/use-debounced";
import type { StaffMeDto } from "@/lib/types/communication";
import type { BoarderOptionDto, ExeatDto, HostelBedDto, HostelDetailDto, HostelDto } from "@/lib/types/operations";
import {
  ApiErrorView,
  Button,
  Card,
  EmptyState,
  ErrorBox,
  Input,
  Modal,
  NoAccess,
  PageHeader,
  PageLoader,
  RuledSheet,
  SearchField,
  Segmented,
  Textarea,
} from "@/components/ui";
import { money, nairaInput, parseNaira } from "../fees/fees-shared";
import { ExeatBadge, ExeatFields, lagosInstant } from "@/components/exeat";
import { StudentPicker, type PickedStudent } from "../ops-shared";

type View = "exeats" | "hostels";

/** Boarding: exeat requests for house masters, and hostels, rooms and beds for leadership. */
export default function HostelPage() {
  const auth = useAuth();
  const me = useApi<StaffMeDto>(auth?.tenant ? "/api/school/staff/me" : null);
  const leadership = can(auth?.tenant?.role, "school.manage");
  const [view, setView] = useState<View>("exeats");
  if (!me.data && !me.error) return <PageLoader />;
  if (me.error) return <ApiErrorView error={me.error} onRetry={me.reload} />;
  if (!leadership && !me.data?.isHouseMaster)
    return <NoAccess text="Boarding is for house masters and the principal. The principal can make you a house master on the Staff page." />;

  return (
    <div className="min-w-0 space-y-4">
      <PageHeader title="Hostel" subtitle="Exeat requests, and who sleeps where this term. A hostel's fee goes on each boarder's invoice." />
      {leadership && (
        <Segmented
          label="Hostel"
          className="max-w-sm"
          value={view}
          onChange={setView}
          items={[
            { value: "exeats", label: "Exeats" },
            { value: "hostels", label: "Hostels and beds" },
          ]}
        />
      )}
      {view === "exeats" || !leadership ? <Exeats /> : <Hostels />}
    </div>
  );
}

// ---------- Exeats ----------

function Exeats() {
  const [status, setStatus] = useState<"Pending" | "all">("Pending");
  const exeats = useApi<ExeatDto[]>(`/api/school/exeats${qs({ status })}`);
  const [deciding, setDeciding] = useState<ExeatDto | null>(null);
  const [creating, setCreating] = useState(false);

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <Segmented
          label="Which requests"
          className="w-full max-w-xs"
          value={status}
          onChange={setStatus}
          items={[
            { value: "Pending", label: "Waiting" },
            { value: "all", label: "All" },
          ]}
        />
        <Button onClick={() => setCreating(true)}>Request an exeat</Button>
      </div>
      {exeats.error && <ApiErrorView error={exeats.error} onRetry={exeats.reload} />}
      {!exeats.data && !exeats.error && <PageLoader />}
      {exeats.data && exeats.data.length === 0 && <EmptyState title={status === "Pending" ? "No requests waiting" : "No exeat requests yet"} />}
      {exeats.data && exeats.data.length > 0 && (
        <RuledSheet label="Exeat requests" busy={exeats.loading}>
          {exeats.data.map((x) => (
            <li key={x.id} className="ruled-pad flex flex-wrap items-start justify-between gap-3 py-3">
              <div className="min-w-0 text-sm">
                <p className="flex flex-wrap items-center gap-2 font-bold text-ink">
                  {x.studentName} <ExeatBadge status={x.status} />
                </p>
                <p className="text-muted">
                  {[x.className, x.hostel].filter(Boolean).join(", ")}
                  {x.className || x.hostel ? ". " : ""}
                  {x.byParent ? "Asked by a parent" : `Asked by ${x.requestedBy}`}
                </p>
                <p className="tnum mt-1">
                  {formatStamp(x.leaveAt)} to {formatStamp(x.returnAt)}
                </p>
                <p className="mt-1 break-words">{x.reason}</p>
                {x.decidedBy && (
                  <p className="mt-1 text-muted">
                    {x.status} by {x.decidedBy}
                    {x.decisionNote ? `: ${x.decisionNote}` : ""}
                  </p>
                )}
              </div>
              {x.status === "Pending" && (
                <Button variant="secondary" className="px-3" onClick={() => setDeciding(x)}>
                  Decide
                </Button>
              )}
            </li>
          ))}
        </RuledSheet>
      )}
      {deciding && (
        <DecideDialog
          exeat={deciding}
          onClose={() => setDeciding(null)}
          onDone={() => {
            setDeciding(null);
            exeats.reload();
          }}
        />
      )}
      {creating && (
        <StaffExeatDialog
          onClose={() => setCreating(false)}
          onDone={() => {
            setCreating(false);
            exeats.reload();
          }}
        />
      )}
    </div>
  );
}

function DecideDialog({ exeat, onClose, onDone }: { exeat: ExeatDto; onClose: () => void; onDone: () => void }) {
  const [note, setNote] = useState("");
  const { busy, error, run } = useAction();
  async function decide(approve: boolean) {
    if ((await run(() => api(`/api/school/exeats/${exeat.id}/decision`, { method: "POST", body: { approve, note: note.trim() || null } }))).ok) onDone();
  }
  return (
    <Modal open title={`Exeat for ${exeat.studentName}`} onClose={onClose}>
      <div className="space-y-4">
        <p className="tnum text-sm">
          {formatStamp(exeat.leaveAt)} to {formatStamp(exeat.returnAt)}
        </p>
        <p className="text-sm break-words">{exeat.reason}</p>
        <Textarea label="Note to the parents (needed to decline)" rows={3} value={note} onChange={(e) => setNote(e.target.value)} error={error?.field("note")} />
        <p className="text-sm text-muted">The parents are told by email and in the app.</p>
        <ErrorBox error={error && !error.field("note") ? error : null} />
        <div className="flex flex-wrap justify-end gap-2">
          <Button variant="danger" loading={busy} onClick={() => decide(false)}>
            Decline
          </Button>
          <Button loading={busy} onClick={() => decide(true)}>
            Approve
          </Button>
        </div>
      </div>
    </Modal>
  );
}

function StaffExeatDialog({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const [q, setQ] = useState("");
  const search = useDebounced(q);
  const boarders = useApi<BoarderOptionDto[]>(search.trim().length >= 2 ? `/api/school/hostels/boarders${qs({ q: search.trim() })}` : null);
  const [student, setStudent] = useState<BoarderOptionDto | null>(null);
  const [leaveAt, setLeaveAt] = useState("");
  const [returnAt, setReturnAt] = useState("");
  const [reason, setReason] = useState("");
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!student) return;
    const body = { studentId: student.studentId, leaveAt: lagosInstant(leaveAt), returnAt: lagosInstant(returnAt), reason };
    if ((await run(() => api("/api/school/exeats", { method: "POST", body }))).ok) onDone();
  }

  return (
    <Modal open title="Request an exeat" onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        {student ? (
          <p className="text-sm">
            Boarder: <span className="font-bold">{student.name}</span>{" "}
            <button type="button" className="text-blazer underline underline-offset-2" onClick={() => setStudent(null)}>
              Change
            </button>
          </p>
        ) : (
          <>
            <SearchField id="exeat-boarder" label="Find the boarder" value={q} onChange={setQ} placeholder="Name or admission number" />
            <ul className="space-y-1">
              {(boarders.data ?? []).map((b) => (
                <li key={b.studentId}>
                  <button type="button" className="w-full rounded-control px-3 py-2 text-left text-sm hover:bg-slate-50" onClick={() => setStudent(b)}>
                    <span className="font-bold">{b.name}</span> <span className="text-muted">{b.detail}</span>
                  </button>
                </li>
              ))}
            </ul>
          </>
        )}
        <ExeatFields leaveAt={leaveAt} setLeaveAt={setLeaveAt} returnAt={returnAt} setReturnAt={setReturnAt} reason={reason} setReason={setReason} error={error} />
        <ErrorBox error={error && !["leaveAt", "returnAt", "reason"].some((f) => error.field(f)) ? error : null} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy} disabled={!student}>
            Send for a decision
          </Button>
        </div>
      </form>
    </Modal>
  );
}

// ---------- Hostels and beds ----------

function Hostels() {
  const hostels = useApi<HostelDto[]>("/api/school/hostels");
  const [open, setOpen] = useState<string | null>(null);
  const [adding, setAdding] = useState(false);
  return (
    <div className="space-y-4">
      <div className="flex justify-end">
        <Button onClick={() => setAdding(true)}>Add a hostel</Button>
      </div>
      {hostels.error && <ApiErrorView error={hostels.error} onRetry={hostels.reload} />}
      {!hostels.data && !hostels.error && <PageLoader />}
      {hostels.data && hostels.data.length === 0 && <EmptyState title="No hostels yet" text="Add each boarding house, then its rooms and beds." />}
      {hostels.data?.map((h) => (
        <Card key={h.id}>
          <div className="flex flex-wrap items-start justify-between gap-3">
            <div>
              <h2 className="slab text-lg font-bold text-ink">{h.name}</h2>
              <p className="text-sm text-muted">
                {h.gender ? `${h.gender}, ` : ""}
                {h.feeMinor > 0 ? `${money(h.feeMinor)} a term` : "no fee"}, {h.rooms} {h.rooms === 1 ? "room" : "rooms"}, {h.occupied} of {h.beds} beds taken this term
              </p>
            </div>
            <Button variant="secondary" className="px-3" onClick={() => setOpen(open === h.id ? null : h.id)}>
              {open === h.id ? "Close" : "Rooms and beds"}
            </Button>
          </div>
          {open === h.id && <HostelBeds id={h.id} onChanged={hostels.reload} />}
        </Card>
      ))}
      {adding && (
        <HostelDialog
          onClose={() => setAdding(false)}
          onDone={() => {
            setAdding(false);
            hostels.reload();
          }}
        />
      )}
    </div>
  );
}

function HostelBeds({ id, onChanged }: { id: string; onChanged: () => void }) {
  const detail = useApi<HostelDetailDto>(`/api/school/hostels/${id}`);
  const [room, setRoom] = useState("");
  const [beds, setBeds] = useState("4");
  const [editing, setEditing] = useState(false);
  const [bed, setBed] = useState<HostelBedDto | null>(null);
  const action = useAction();
  const d = detail.data;

  async function addRoom(e: FormEvent) {
    e.preventDefault();
    const done = await action.run(() => api<HostelDetailDto>(`/api/school/hostels/${id}/rooms`, { method: "POST", body: { name: room, beds: Number(beds) || 0 } }));
    if (done.ok) {
      setRoom("");
      detail.setData(done.data);
      onChanged();
    }
  }

  async function free(b: HostelBedDto) {
    if (!window.confirm(`Free bed ${b.label} (${b.studentName}) for this term? The hostel fee leaves their invoice.`)) return;
    if ((await action.run(() => api(`/api/school/hostel-beds/${b.id}/allocation`, { method: "DELETE" }))).ok) {
      detail.reload();
      onChanged();
    }
  }

  if (detail.error) return <ApiErrorView error={detail.error} onRetry={detail.reload} />;
  if (!d) return <PageLoader />;
  return (
    <div className="mt-4 space-y-4">
      <ErrorBox error={action.error} />
      {d.rooms.length === 0 && <p className="text-sm text-muted">No rooms yet.</p>}
      {d.rooms.map((r) => (
        <div key={r.id}>
          <h3 className="text-sm font-bold text-ink">Room {r.name}</h3>
          <ul className="mt-1 grid gap-1 sm:grid-cols-2">
            {r.beds.map((b) => (
              <li key={b.id} className="flex items-center justify-between gap-2 rounded-control border border-rule px-3 py-2 text-sm">
                <span className="min-w-0">
                  Bed {b.label}: {b.studentName ? <span className="font-bold">{b.studentName}</span> : <span className="text-muted">free</span>}
                  {b.className ? <span className="text-muted"> ({b.className})</span> : null}
                </span>
                {b.studentId ? (
                  <Button variant="ghost" className="px-2.5" onClick={() => free(b)}>
                    Free
                  </Button>
                ) : (
                  <Button variant="ghost" className="px-2.5" onClick={() => setBed(b)}>
                    Allocate
                  </Button>
                )}
              </li>
            ))}
          </ul>
        </div>
      ))}
      <form onSubmit={addRoom} className="flex flex-wrap items-end gap-2">
        <Input label="New room" value={room} onChange={(e) => setRoom(e.target.value)} className="w-40" />
        <Input label="Beds" type="number" min={1} max={50} value={beds} onChange={(e) => setBeds(e.target.value)} className="w-24" />
        <Button type="submit" variant="secondary" loading={action.busy} disabled={!room.trim()}>
          Add room
        </Button>
        <Button variant="ghost" onClick={() => setEditing(true)}>
          Edit hostel
        </Button>
      </form>
      {bed && (
        <AllocateDialog
          bed={bed}
          onClose={() => setBed(null)}
          onDone={(data) => {
            setBed(null);
            detail.setData(data);
            onChanged();
          }}
        />
      )}
      {editing && (
        <HostelDialog
          hostel={d}
          onClose={() => setEditing(false)}
          onDone={() => {
            setEditing(false);
            detail.reload();
            onChanged();
          }}
        />
      )}
    </div>
  );
}

function AllocateDialog({ bed, onClose, onDone }: { bed: HostelBedDto; onClose: () => void; onDone: (d: HostelDetailDto) => void }) {
  const [student, setStudent] = useState<PickedStudent | null>(null);
  const { busy, error, run } = useAction();
  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!student) return;
    const done = await run(() => api<HostelDetailDto>(`/api/school/hostel-beds/${bed.id}/allocation`, { method: "PUT", body: { studentId: student.id } }));
    if (done.ok) onDone(done.data);
  }
  return (
    <Modal open title={`Allocate bed ${bed.label}`} onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        <StudentPicker id="bed-student" value={student} onChange={setStudent} />
        <p className="text-sm text-muted">For this term. A student with another bed this term moves here, and the hostel fee goes on their invoice.</p>
        <ErrorBox error={error} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy} disabled={!student}>
            Allocate
          </Button>
        </div>
      </form>
    </Modal>
  );
}

function HostelDialog({ hostel, onClose, onDone }: { hostel?: HostelDetailDto; onClose: () => void; onDone: () => void }) {
  const [name, setName] = useState(hostel?.name ?? "");
  const [gender, setGender] = useState(hostel?.gender ?? "");
  const [fee, setFee] = useState(hostel ? nairaInput(hostel.feeMinor) : "");
  const [problem, setProblem] = useState<string | null>(null);
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    setProblem(null);
    const feeMinor = fee.trim() === "" || fee.trim() === "0" ? 0 : parseNaira(fee);
    if (feeMinor === null) {
      setProblem("Enter the fee in naira, such as 150000, or 0 for none.");
      return;
    }
    const body = { name, gender, feeMinor };
    const done = hostel
      ? await run(() => api(`/api/school/hostels/${hostel.id}`, { method: "PUT", body }))
      : await run(() => api("/api/school/hostels", { method: "POST", body }));
    if (done.ok) onDone();
  }

  async function remove() {
    if (!hostel || !window.confirm(`Delete ${hostel.name}?`)) return;
    if ((await run(() => api(`/api/school/hostels/${hostel.id}`, { method: "DELETE" }))).ok) onDone();
  }

  return (
    <Modal open title={hostel ? `Edit ${hostel.name}` : "Add a hostel"} onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} error={error?.field("name")} required />
        <Input label="For (optional)" value={gender} onChange={(e) => setGender(e.target.value)} error={error?.field("gender")} hint="Such as Girls or Boys." />
        <Input label="Fee per term (₦)" inputMode="decimal" value={fee} onChange={(e) => setFee(e.target.value)} error={problem ?? error?.field("feeMinor")} hint="0 for no fee." />
        <ErrorBox error={error && !["name", "gender", "feeMinor"].some((f) => error.field(f)) ? error : null} />
        <div className="flex flex-wrap justify-between gap-2">
          {hostel ? (
            <Button variant="danger" onClick={remove}>
              Delete hostel
            </Button>
          ) : (
            <span />
          )}
          <div className="flex gap-2">
            <Button variant="secondary" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={busy}>
              Save
            </Button>
          </div>
        </div>
      </form>
    </Modal>
  );
}
