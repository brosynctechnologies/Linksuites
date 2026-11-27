"use client";

import { useState, type FormEvent } from "react";
import { api, downloadFile } from "@/lib/api";
import { formatDay, lagosToday } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { useCan } from "@/lib/roles";
import { qs, useApi } from "@/lib/use-api";
import type { SchoolBusDto, TransportAssignmentDto, TransportRouteDto } from "@/lib/types/operations";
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
  Segmented,
  Select,
  Textarea,
  ruledRowClass,
} from "@/components/ui";
import { money, nairaInput, parseNaira } from "../fees/fees-shared";
import { StudentPicker, timeOrNull, type PickedStudent } from "../ops-shared";

type View = "routes" | "students" | "buses";

/** School transport: routes and stops with a fee per term, the students on each route this term, and the buses. Leadership only. */
export default function TransportPage() {
  const canManage = useCan("school.manage");
  const [view, setView] = useState<View>("routes");
  if (!canManage) return <NoAccess text="Transport is set up by the proprietor and the principal." />;
  return (
    <div className="min-w-0 space-y-4">
      <PageHeader title="Transport" subtitle="Routes, stops and buses. A route's fee goes on the fee invoice of each student on it this term." />
      <Segmented
        label="Transport"
        className="max-w-md"
        value={view}
        onChange={setView}
        items={[
          { value: "routes", label: "Routes" },
          { value: "students", label: "Students" },
          { value: "buses", label: "Buses" },
        ]}
      />
      {view === "routes" && <Routes />}
      {view === "students" && <Riders />}
      {view === "buses" && <Buses />}
    </div>
  );
}

// ---------- Routes ----------

function Routes() {
  const routes = useApi<TransportRouteDto[]>("/api/school/transport/routes");
  const buses = useApi<SchoolBusDto[]>("/api/school/transport/buses");
  const [editing, setEditing] = useState<TransportRouteDto | "new" | null>(null);
  const [day, setDay] = useState(lagosToday());
  const action = useAction();

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <Input label="Manifest date" type="date" value={day} onChange={(e) => setDay(e.target.value)} className="w-48" />
        <Button onClick={() => setEditing("new")}>Add a route</Button>
      </div>
      <ErrorBox error={action.error} />
      {routes.error && <ApiErrorView error={routes.error} onRetry={routes.reload} />}
      {!routes.data && !routes.error && <PageLoader />}
      {routes.data && routes.data.length === 0 && <EmptyState title="No routes yet" text="Add a route with its stops, then put students on it." />}
      {routes.data?.map((r) => (
        <Card key={r.id}>
          <div className="flex flex-wrap items-start justify-between gap-3">
            <div className="min-w-0">
              <h2 className="slab text-lg font-bold break-words text-ink">{r.name}</h2>
              <p className="text-sm text-muted">
                {r.feeMinor > 0 ? `${money(r.feeMinor)} a term` : "No fee"}
                {r.busName ? `, ${r.busName}` : ", no bus yet"}, {r.assigned}
                {r.capacity !== null ? ` of ${r.capacity} seats` : r.assigned === 1 ? " student" : " students"} this term
              </p>
              {r.description && <p className="mt-1 text-sm">{r.description}</p>}
            </div>
            <div className="flex flex-wrap gap-1">
              <Button
                variant="secondary"
                className="px-3"
                loading={action.busy}
                onClick={() => action.run(() => downloadFile(`/api/school/transport/routes/${r.id}/manifest.pdf${qs({ date: day })}`, `manifest-${r.name}-${day}.pdf`))}
              >
                Manifest for {formatDay(day)}
              </Button>
              <Button variant="ghost" className="px-2.5" onClick={() => setEditing(r)}>
                Edit
              </Button>
            </div>
          </div>
          <ol className="mt-3 space-y-1 text-sm">
            {r.stops.map((s) => (
              <li key={s.id} className="flex flex-wrap justify-between gap-2">
                <span>
                  {s.order}. {s.name}
                </span>
                <span className="tnum text-muted">
                  {s.pickupTime ? `pick-up ${s.pickupTime}` : ""}
                  {s.dropOffTime ? `, drop-off ${s.dropOffTime}` : ""} · {s.students} {s.students === 1 ? "student" : "students"}
                </span>
              </li>
            ))}
          </ol>
        </Card>
      ))}
      {editing && (
        <RouteDialog
          route={editing === "new" ? null : editing}
          buses={buses.data ?? []}
          onClose={() => setEditing(null)}
          onDone={() => {
            setEditing(null);
            routes.reload();
          }}
        />
      )}
    </div>
  );
}

interface StopRow {
  id: string | null;
  name: string;
  pickupTime: string;
  dropOffTime: string;
}

function RouteDialog({ route, buses, onClose, onDone }: { route: TransportRouteDto | null; buses: SchoolBusDto[]; onClose: () => void; onDone: () => void }) {
  const [name, setName] = useState(route?.name ?? "");
  const [description, setDescription] = useState(route?.description ?? "");
  const [fee, setFee] = useState(route ? nairaInput(route.feeMinor) : "");
  const [busId, setBusId] = useState(route?.busId ?? "");
  const [stops, setStops] = useState<StopRow[]>(
    route?.stops.map((s) => ({ id: s.id, name: s.name, pickupTime: s.pickupTime ?? "", dropOffTime: s.dropOffTime ?? "" })) ?? [{ id: null, name: "", pickupTime: "", dropOffTime: "" }],
  );
  const [problem, setProblem] = useState<string | null>(null);
  const { busy, error, run } = useAction();

  const setStop = (i: number, patch: Partial<StopRow>) => setStops((list) => list.map((s, j) => (j === i ? { ...s, ...patch } : s)));

  async function submit(e: FormEvent) {
    e.preventDefault();
    setProblem(null);
    const feeMinor = fee.trim() === "" || fee.trim() === "0" ? 0 : parseNaira(fee);
    if (feeMinor === null) {
      setProblem("Enter the fee in naira, such as 25000, or 0 for none.");
      return;
    }
    const body = {
      name,
      description,
      feeMinor,
      busId: busId || null,
      stops: stops.map((s) => ({ id: s.id, name: s.name, pickupTime: timeOrNull(s.pickupTime), dropOffTime: timeOrNull(s.dropOffTime) })),
    };
    const done = route
      ? await run(() => api(`/api/school/transport/routes/${route.id}`, { method: "PUT", body }))
      : await run(() => api("/api/school/transport/routes", { method: "POST", body }));
    if (done.ok) onDone();
  }

  async function remove() {
    if (!route || !window.confirm(`Delete the route ${route.name}?`)) return;
    if ((await run(() => api(`/api/school/transport/routes/${route.id}`, { method: "DELETE" }))).ok) onDone();
  }

  const fields = ["name", "description", "feeMinor", "busId", "stops"];
  return (
    <Modal open title={route ? `Edit ${route.name}` : "Add a route"} onClose={onClose} wide>
      <form onSubmit={submit} className="space-y-4">
        <Input label="Route name" value={name} onChange={(e) => setName(e.target.value)} error={error?.field("name")} required />
        <Textarea label="Areas covered (optional)" rows={2} value={description} onChange={(e) => setDescription(e.target.value)} error={error?.field("description")} />
        <div className="grid gap-4 sm:grid-cols-2">
          <Input label="Fee per term (₦)" inputMode="decimal" value={fee} onChange={(e) => setFee(e.target.value)} error={problem ?? error?.field("feeMinor")} hint="0 for no fee." />
          <Select label="Bus" value={busId} onChange={(e) => setBusId(e.target.value)} error={error?.field("busId")}>
            <option value="">No bus yet</option>
            {buses.map((b) => (
              <option key={b.id} value={b.id}>
                {b.name} ({b.capacity} seats)
              </option>
            ))}
          </Select>
        </div>
        <fieldset className="space-y-2">
          <legend className="text-sm font-bold text-ink">Stops, in order</legend>
          {stops.map((s, i) => (
            <div key={i} className="grid grid-cols-[minmax(0,1fr)_6.5rem_6.5rem_auto] items-end gap-2">
              <Input label={`Stop ${i + 1}`} srLabel={i > 0} value={s.name} onChange={(e) => setStop(i, { name: e.target.value })} />
              <Input label="Pick-up" srLabel={i > 0} type="time" value={s.pickupTime} onChange={(e) => setStop(i, { pickupTime: e.target.value })} />
              <Input label="Drop-off" srLabel={i > 0} type="time" value={s.dropOffTime} onChange={(e) => setStop(i, { dropOffTime: e.target.value })} />
              <Button variant="ghost" className="px-2.5" aria-label={`Remove stop ${i + 1}`} disabled={stops.length === 1} onClick={() => setStops((l) => l.filter((_, j) => j !== i))}>
                Remove
              </Button>
            </div>
          ))}
          {error?.field("stops") && <p className="text-sm text-brick">{error.field("stops")}</p>}
          <Button variant="secondary" onClick={() => setStops((l) => [...l, { id: null, name: "", pickupTime: "", dropOffTime: "" }])}>
            Add a stop
          </Button>
        </fieldset>
        <ErrorBox error={error && !fields.some((f) => error.field(f)) ? error : null} />
        <div className="flex flex-wrap justify-between gap-2">
          {route ? (
            <Button variant="danger" onClick={remove}>
              Delete route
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

// ---------- Students on routes ----------

function Riders() {
  const routes = useApi<TransportRouteDto[]>("/api/school/transport/routes");
  const [routeId, setRouteId] = useState("");
  const riders = useApi<TransportAssignmentDto[]>(`/api/school/transport/assignments${qs({ routeId: routeId || undefined })}`);
  const [assigning, setAssigning] = useState<TransportAssignmentDto | "new" | null>(null);
  const action = useAction();

  async function remove(r: TransportAssignmentDto) {
    if (!window.confirm(`Take ${r.studentName} off school transport this term? The transport fee leaves their invoice.`)) return;
    if ((await action.run(() => api(`/api/school/transport/assignments/${r.studentId}`, { method: "DELETE" }))).ok) riders.reload();
  }

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-end justify-between gap-3">
        <Select label="Route" value={routeId} onChange={(e) => setRouteId(e.target.value)} className="w-56">
          <option value="">Every route</option>
          {routes.data?.map((r) => (
            <option key={r.id} value={r.id}>
              {r.name}
            </option>
          ))}
        </Select>
        <Button onClick={() => setAssigning("new")} disabled={!routes.data?.length}>
          Put a student on a route
        </Button>
      </div>
      <ErrorBox error={action.error} />
      {riders.error && <ApiErrorView error={riders.error} onRetry={riders.reload} />}
      {!riders.data && !riders.error && <PageLoader />}
      {riders.data && riders.data.length === 0 && <EmptyState title="No students on school transport this term" />}
      {riders.data && riders.data.length > 0 && (
        <RuledSheet label="Students on routes" busy={riders.loading} template="minmax(0,1.3fr) minmax(0,1fr) auto" head={[{ label: "Student" }, { label: "Route and stop" }, { label: "" }]}>
          {riders.data.map((r) => (
            <li key={r.studentId} className={ruledRowClass}>
              <span className="min-w-0">
                <span className="block font-bold break-words text-ink">{r.studentName}</span>
                <span className="tnum block text-xs text-muted">
                  {r.admissionNo}
                  {r.className ? `, ${r.className}` : ""}
                </span>
              </span>
              <span className="text-sm">
                {r.routeName}, {r.stopName}
              </span>
              <span className="flex justify-end gap-1">
                <Button variant="ghost" className="px-2.5" onClick={() => setAssigning(r)}>
                  Move
                </Button>
                <Button variant="ghost" className="px-2.5 text-brick" onClick={() => remove(r)}>
                  Remove
                </Button>
              </span>
            </li>
          ))}
        </RuledSheet>
      )}
      {assigning && routes.data && (
        <AssignDialog
          routes={routes.data}
          current={assigning === "new" ? null : assigning}
          onClose={() => setAssigning(null)}
          onDone={() => {
            setAssigning(null);
            riders.reload();
            routes.reload();
          }}
        />
      )}
    </div>
  );
}

function AssignDialog({ routes, current, onClose, onDone }: { routes: TransportRouteDto[]; current: TransportAssignmentDto | null; onClose: () => void; onDone: () => void }) {
  const [student, setStudent] = useState<PickedStudent | null>(current ? { id: current.studentId, name: current.studentName, detail: current.admissionNo } : null);
  const [routeId, setRouteId] = useState(current?.routeId ?? routes[0]?.id ?? "");
  const route = routes.find((r) => r.id === routeId);
  const [stopId, setStopId] = useState(current?.stopId ?? "");
  const { busy, error, run } = useAction();
  const chosenStop = route?.stops.some((s) => s.id === stopId) ? stopId : (route?.stops[0]?.id ?? "");

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!student || !routeId || !chosenStop) return;
    const done = await run(() => api(`/api/school/transport/assignments/${student.id}`, { method: "PUT", body: { routeId, stopId: chosenStop } }));
    if (done.ok) onDone();
  }

  return (
    <Modal open title={current ? `Move ${current.studentName}` : "Put a student on a route"} onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        {current ? <p className="text-sm font-bold">{current.studentName}</p> : <StudentPicker id="transport-student" value={student} onChange={setStudent} />}
        <Select label="Route" value={routeId} onChange={(e) => setRouteId(e.target.value)} error={error?.field("routeId")}>
          {routes.map((r) => (
            <option key={r.id} value={r.id}>
              {r.name}
              {r.capacity !== null ? ` (${r.assigned} of ${r.capacity} seats)` : ""}
            </option>
          ))}
        </Select>
        <Select label="Stop" value={chosenStop} onChange={(e) => setStopId(e.target.value)} error={error?.field("stopId")}>
          {route?.stops.map((s) => (
            <option key={s.id} value={s.id}>
              {s.name}
              {s.pickupTime ? `, ${s.pickupTime}` : ""}
            </option>
          ))}
        </Select>
        <p className="text-sm text-muted">The route&apos;s fee goes on the student&apos;s invoice for this term.</p>
        <ErrorBox error={error && !error.field("routeId") && !error.field("stopId") ? error : null} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy} disabled={!student}>
            Save
          </Button>
        </div>
      </form>
    </Modal>
  );
}

// ---------- Buses ----------

function Buses() {
  const buses = useApi<SchoolBusDto[]>("/api/school/transport/buses");
  const [editing, setEditing] = useState<SchoolBusDto | "new" | null>(null);
  return (
    <div className="space-y-4">
      <div className="flex justify-end">
        <Button onClick={() => setEditing("new")}>Add a bus</Button>
      </div>
      {buses.error && <ApiErrorView error={buses.error} onRetry={buses.reload} />}
      {!buses.data && !buses.error && <PageLoader />}
      {buses.data && buses.data.length === 0 && <EmptyState title="No buses yet" text="Add a bus to limit a route to its seats and print its driver on the manifest." />}
      {buses.data && buses.data.length > 0 && (
        <RuledSheet label="Buses">
          {buses.data.map((b) => (
            <li key={b.id} className="ruled-pad flex flex-wrap items-center justify-between gap-2 py-3">
              <span className="min-w-0 text-sm">
                <span className="block font-bold text-ink">
                  {b.name}
                  {b.plateNo ? ` (${b.plateNo})` : ""}
                </span>
                <span className="text-muted">
                  {b.capacity} seats{b.driverName ? `, driver ${b.driverName}` : ""}
                  {b.driverPhone ? `, ${b.driverPhone}` : ""}
                </span>
              </span>
              <Button variant="ghost" className="px-2.5" onClick={() => setEditing(b)}>
                Edit
              </Button>
            </li>
          ))}
        </RuledSheet>
      )}
      {editing && (
        <BusDialog
          bus={editing === "new" ? null : editing}
          onClose={() => setEditing(null)}
          onDone={() => {
            setEditing(null);
            buses.reload();
          }}
        />
      )}
    </div>
  );
}

function BusDialog({ bus, onClose, onDone }: { bus: SchoolBusDto | null; onClose: () => void; onDone: () => void }) {
  const [name, setName] = useState(bus?.name ?? "");
  const [plateNo, setPlateNo] = useState(bus?.plateNo ?? "");
  const [capacity, setCapacity] = useState(String(bus?.capacity ?? 30));
  const [driverName, setDriverName] = useState(bus?.driverName ?? "");
  const [driverPhone, setDriverPhone] = useState(bus?.driverPhone ?? "");
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const body = { name, plateNo, capacity: Number(capacity) || 0, driverName, driverPhone };
    const done = bus
      ? await run(() => api(`/api/school/transport/buses/${bus.id}`, { method: "PUT", body }))
      : await run(() => api("/api/school/transport/buses", { method: "POST", body }));
    if (done.ok) onDone();
  }

  async function remove() {
    if (!bus || !window.confirm(`Delete ${bus.name}? Its routes keep running without a bus.`)) return;
    if ((await run(() => api(`/api/school/transport/buses/${bus.id}`, { method: "DELETE" }))).ok) onDone();
  }

  const fields = ["name", "plateNo", "capacity", "driverName", "driverPhone"];
  return (
    <Modal open title={bus ? `Edit ${bus.name}` : "Add a bus"} onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} error={error?.field("name")} hint="Such as Bus 1 or the blue Coaster." required />
        <div className="grid gap-4 sm:grid-cols-2">
          <Input label="Plate number (optional)" value={plateNo} onChange={(e) => setPlateNo(e.target.value)} error={error?.field("plateNo")} />
          <Input label="Seats" type="number" min={1} max={200} value={capacity} onChange={(e) => setCapacity(e.target.value)} error={error?.field("capacity")} />
          <Input label="Driver (optional)" value={driverName} onChange={(e) => setDriverName(e.target.value)} error={error?.field("driverName")} />
          <Input label="Driver's phone (optional)" type="tel" value={driverPhone} onChange={(e) => setDriverPhone(e.target.value)} error={error?.field("driverPhone")} />
        </div>
        <ErrorBox error={error && !fields.some((f) => error.field(f)) ? error : null} />
        <div className="flex flex-wrap justify-between gap-2">
          {bus ? (
            <Button variant="danger" onClick={remove}>
              Delete bus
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
