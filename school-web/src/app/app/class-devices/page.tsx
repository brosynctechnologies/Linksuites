"use client";

import { useEffect, useState } from "react";
import { api } from "@/lib/api";
import { formatStamp } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { useRole } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import { CODE_LENGTH, PICTURES, codeWords } from "@/lib/pictures";
import type { ClassDeviceDto, ClassDeviceLinkDto, ClassDevicePupilDto, ClassDeviceSettingsDto, PupilCodeDto } from "@/lib/types/devices";
import { ApiErrorView, Badge, Button, EmptyState, ErrorBox, Notice, PageHeader, PageLoader, RuledSheet, Select, cx, panelClass } from "@/components/ui";
import { AcademicNoAccess, useAcademicClasses, useReadOnly } from "../scores/academic-shared";

/**
 * Class device sign-in (nursery logins): the class teacher, or the principal, turns it on for a class without student logins, gives
 * each pupil a four-picture code, and makes a short-lived code to set up the school's tablet for the class.
 */
export default function ClassDevicesPage() {
  const role = useRole();
  const readOnly = useReadOnly();
  const academic = useAcademicClasses();
  const [pick, setPick] = useState("");

  if (role === "Accountant") return <AcademicNoAccess what="Class devices" />;

  // Leadership sees every class; a teacher only the classes they are class teacher of.
  const classes = academic.leadership ? academic.classes : academic.classes.filter((c) => academic.classTeacherOf.has(c.id));
  const classId = classes.some((c) => c.id === pick) ? pick : (classes[0]?.id ?? "");

  return (
    <div className="min-w-0 space-y-4">
      <PageHeader
        title="Class devices"
        subtitle="Young pupils sign in on the school's own tablet by tapping their picture code, and use Play only."
      />
      {academic.error && <ApiErrorView error={academic.error} onRetry={academic.reload} />}
      {!academic.loaded && !academic.error && <PageLoader />}
      {academic.loaded && classes.length === 0 && (
        <EmptyState title="No class to set up" text="Class device sign-in is run by a class's class teacher. Ask the principal to make you one." />
      )}
      {classes.length > 0 && (
        <>
          <div className="w-full min-w-0 sm:w-64">
            <Select label="Class" value={classId} onChange={(e) => setPick(e.target.value)}>
              {classes.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </Select>
          </div>
          {classId && <ClassPanel key={classId} classId={classId} readOnly={readOnly} />}
        </>
      )}
    </div>
  );
}

function ClassPanel({ classId, readOnly }: { classId: string; readOnly: boolean }) {
  const view = useApi<ClassDeviceSettingsDto>(`/api/school/classes/${classId}/device-sign-in`);
  const toggle = useAction();
  const link = useAction();
  const [code, setCode] = useState<ClassDeviceLinkDto | null>(null);

  if (view.error) return <ApiErrorView error={view.error} onRetry={view.reload} />;
  if (!view.data) return <PageLoader />;
  const s = view.data;

  async function setEnabled(enabled: boolean) {
    if (!enabled && !window.confirm("Turn off class device sign-in? Every tablet set up for this class is signed out at once.")) return;
    const res = await toggle.run(() => api<ClassDeviceSettingsDto>(`/api/school/classes/${classId}/device-sign-in`, { method: "PUT", body: { enabled } }));
    if (res.ok) {
      view.setData(res.data);
      setCode(null);
    }
  }

  async function makeLink() {
    const res = await link.run(() => api<ClassDeviceLinkDto>(`/api/school/classes/${classId}/device-link`, { method: "POST" }));
    if (res.ok) setCode(res.data);
  }

  if (!s.allowed) {
    return <Notice>Pupils in {s.className} sign in with their own login, so class device sign-in is not used for this class.</Notice>;
  }

  return (
    <div className="min-w-0 space-y-4">
      <section className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")}>
        <div className="flex min-w-0 flex-wrap items-center justify-between gap-2">
          <h2 className="font-bold text-ink">Class device sign-in</h2>
          <Badge tone={s.enabled ? "pass" : "neutral"}>{s.enabled ? "On" : "Off"}</Badge>
        </div>
        <p className="text-sm text-slate-700">
          When it is on, a tablet you set up for {s.className} shows the class&apos;s names. A pupil taps their name, then their four pictures, and plays.
          Nothing else in SchoolLink opens there, and it works on no other device.
        </p>
        <ErrorBox error={toggle.error ?? link.error} />
        {!readOnly && (
          <div className="flex flex-wrap gap-2">
            <Button variant={s.enabled ? "secondary" : "primary"} loading={toggle.busy} onClick={() => setEnabled(!s.enabled)}>
              {s.enabled ? "Turn off" : "Turn on"}
            </Button>
            {s.enabled && (
              <Button loading={link.busy} onClick={makeLink}>
                Set up a tablet
              </Button>
            )}
          </div>
        )}
        {code && <SetupCode code={code} />}
      </section>

      {s.enabled && <Devices devices={s.devices} readOnly={readOnly} onEnded={view.reload} />}

      <section className="min-w-0 space-y-2" aria-labelledby="pupil-codes">
        <h2 id="pupil-codes" className="font-bold text-ink">
          Picture codes
        </h2>
        <p className="text-sm text-muted">Choose four pictures for each pupil and tell them their code. Setting a code again also unlocks a pupil after too many wrong tries.</p>
        {s.pupils.length === 0 ? (
          <EmptyState title="No pupils" text="Add pupils to this class first." />
        ) : (
          <RuledSheet label="Pupils" busy={view.loading}>
            {s.pupils.map((p) => (
              <PupilRow key={p.studentId} pupil={p} readOnly={readOnly} onSaved={view.reload} />
            ))}
          </RuledSheet>
        )}
      </section>
    </div>
  );
}

function SetupCode({ code }: { code: ClassDeviceLinkDto }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, []);
  const left = Math.max(0, Math.ceil((new Date(code.expiresAt).getTime() - now) / 1000));
  return (
    <div className="rounded-control border border-rule bg-surface p-3">
      {left > 0 ? (
        <>
          <p className="text-sm text-slate-700">
            On the tablet, open your school&apos;s SchoolLink page and add <span className="font-mono">/device</span> to the address, then enter this code. It works once.
          </p>
          <p className="slab tnum mt-2 text-3xl font-bold tracking-[0.3em] text-ink" aria-label={`Setup code ${code.code.split("").join(" ")}`}>
            {code.code.slice(0, 4)}-{code.code.slice(4)}
          </p>
          <p className="tnum text-xs text-muted">
            Runs out in {Math.floor(left / 60)}:{String(left % 60).padStart(2, "0")}
          </p>
        </>
      ) : (
        <p className="text-sm text-muted">This setup code has run out. Make a new one.</p>
      )}
    </div>
  );
}

function Devices({ devices, readOnly, onEnded }: { devices: ClassDeviceDto[]; readOnly: boolean; onEnded: () => void }) {
  const end = useAction();
  const [ending, setEnding] = useState<string | null>(null);
  async function doEnd(device: ClassDeviceDto) {
    if (!window.confirm("Sign this tablet out? A pupil playing on it is signed out too, and the tablet needs a new setup code.")) return;
    setEnding(device.id);
    const res = await end.run(() => api<ClassDeviceDto>(`/api/school/class-devices/${device.id}/end`, { method: "POST" }));
    setEnding(null);
    if (res.ok) onEnded();
  }
  return (
    <section className="min-w-0 space-y-2" aria-labelledby="tablets">
      <h2 id="tablets" className="font-bold text-ink">
        Tablets
      </h2>
      <ErrorBox error={end.error} />
      {devices.length === 0 ? (
        <p className="text-sm text-muted">No tablet is set up for this class.</p>
      ) : (
        <RuledSheet label="Tablets">
          {devices.map((d) => (
            <li key={d.id} className="ruled-pad flex min-w-0 flex-wrap items-center justify-between gap-2 py-3">
              <span className="min-w-0">
                <span className="block text-sm font-bold text-ink">{d.label ?? "Tablet"}</span>
                <span className="tnum block text-xs text-muted">
                  Set up {formatStamp(d.registeredAt)} · works until {formatStamp(d.expiresAt)}
                  {d.lastSeenAt ? ` · last used ${formatStamp(d.lastSeenAt)}` : ""}
                </span>
              </span>
              {!readOnly && (
                <Button variant="secondary" loading={ending === d.id} disabled={!!ending && ending !== d.id} onClick={() => doEnd(d)}>
                  Sign out tablet
                </Button>
              )}
            </li>
          ))}
        </RuledSheet>
      )}
    </section>
  );
}

function PupilRow({ pupil, readOnly, onSaved }: { pupil: ClassDevicePupilDto; readOnly: boolean; onSaved: () => void }) {
  const [editing, setEditing] = useState(false);
  const [code, setCode] = useState<number[]>([]);
  const [saved, setSaved] = useState<number[] | null>(null);
  const save = useAction();

  async function submit() {
    const res = await save.run(() => api<PupilCodeDto>(`/api/school/students/${pupil.studentId}/picture-code`, { method: "PUT", body: { code } }));
    if (res.ok) {
      setSaved(code);
      setEditing(false);
      setCode([]);
      onSaved();
    }
  }

  return (
    <li className="ruled-pad w-full min-w-0 space-y-2 py-3">
      <div className="flex min-w-0 flex-wrap items-center justify-between gap-2">
        <span className="min-w-0 text-sm font-bold break-words text-ink">
          {pupil.firstName} {pupil.lastName}
        </span>
        <span className="flex flex-wrap items-center gap-1.5">
          {pupil.needsNewCode ? (
            <Badge tone="brick">Locked: set a new code</Badge>
          ) : (
            pupil.lockedUntil && <Badge tone="brick">Locked until {formatStamp(pupil.lockedUntil)}</Badge>
          )}
          <Badge tone={pupil.hasCode ? "pass" : "neutral"}>{pupil.hasCode ? "Has a code" : "No code"}</Badge>
          {!readOnly && !editing && (
            <Button variant="secondary" onClick={() => setEditing(true)}>
              {pupil.hasCode ? "Change code" : "Set code"}
            </Button>
          )}
        </span>
      </div>
      {saved && !editing && (
        <p className="text-sm text-slate-700" role="status">
          New code: <span aria-hidden>{saved.map((n) => PICTURES[n].emoji).join(" ")}</span> ({codeWords(saved)}). Tell {pupil.firstName}.
        </p>
      )}
      {editing && (
        <div className="min-w-0 space-y-2">
          <p className="text-sm text-slate-700">
            Tap four pictures in order: <span className="text-lg">{code.map((n) => PICTURES[n].emoji).join(" ") || "…"}</span>
          </p>
          <div className="grid max-w-md grid-cols-5 gap-1.5" role="group" aria-label="Pictures">
            {PICTURES.map((p, i) => (
              <button
                key={p.name}
                type="button"
                aria-label={`${p.name} (${i})`}
                disabled={code.length >= CODE_LENGTH}
                onClick={() => setCode((c) => (c.length < CODE_LENGTH ? [...c, i] : c))}
                className="flex aspect-square items-center justify-center rounded-control border border-rule bg-surface text-2xl hover:bg-slate-50 disabled:opacity-50"
              >
                {p.emoji}
              </button>
            ))}
          </div>
          <ErrorBox error={save.error} />
          <div className="flex flex-wrap gap-2">
            <Button disabled={code.length !== CODE_LENGTH} loading={save.busy} onClick={submit}>
              Save code
            </Button>
            <Button variant="secondary" disabled={code.length === 0} onClick={() => setCode((c) => c.slice(0, -1))}>
              Undo
            </Button>
            <Button
              variant="secondary"
              onClick={() => {
                setEditing(false);
                setCode([]);
              }}
            >
              Cancel
            </Button>
          </div>
        </div>
      )}
    </li>
  );
}
