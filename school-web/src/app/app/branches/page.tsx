"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useAction } from "@/lib/mutate";
import { useCan } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import type { GroupDto, MyBusinessDto, SchoolBranchFiguresDto, SchoolGroupDashboardDto } from "@/lib/types/branches";
import { ApiErrorView, Badge, Button, Card, Checkbox, EmptyState, ErrorBox, Input, Modal, NoAccess, PageHeader, PageLoader, SectionTitle, Select } from "@/components/ui";
import { money } from "../fees/fees-shared";

/**
 * Wave 4 multi-branch: the proprietor's campuses as one group. Each campus is its own school (students, staff, fees, plan); this page
 * adds their figures up and adds or removes campuses. The proprietor only; the head office manages, any campus reads.
 */
export default function BranchesPage() {
  const allowed = useCan("branches.manage");
  const group = useApi<GroupDto>(allowed ? "/api/group" : null);
  if (!allowed) return <NoAccess text="Branches are for the proprietor." />;
  if (group.loading && !group.data) return <PageLoader />;
  if (group.error?.status === 404) return <StartGroup onDone={group.reload} />;
  if (group.error?.status === 403) return <NoAccess text={group.error.message} />;
  if (group.error || !group.data) return <ErrorBox error={group.error} onRetry={group.reload} />;
  return <Group group={group.data} reload={group.reload} />;
}

function StartGroup({ onDone }: { onDone: () => void }) {
  const [name, setName] = useState("");
  const action = useAction();
  async function submit(e: FormEvent) {
    e.preventDefault();
    const r = await action.run(() => api<GroupDto>("/api/group", { method: "POST", body: { name } }));
    if (r.ok) onDone();
  }
  return (
    <div className="min-w-0 space-y-4">
      <PageHeader title="Branches" subtitle="Run several campuses under one sign-in. Each campus keeps its own students, staff and fees; you see them added up here." />
      <Card className="p-5">
        <form onSubmit={submit} className="max-w-md space-y-3">
          <p className="text-sm text-slate-600">
            This school becomes the head office of the group. Groups need the Premium plan, which takes up to 10 campuses.
          </p>
          <Input label="Group name" value={name} onChange={(e) => setName(e.target.value)} placeholder="Hilltop Schools" required maxLength={100} />
          <ApiErrorView error={action.error} plan="Premium" />
          <Button type="submit" loading={action.busy}>
            Start a group
          </Button>
        </form>
      </Card>
    </div>
  );
}

function Group({ group, reload }: { group: GroupDto; reload: () => void }) {
  const dashboard = useApi<SchoolGroupDashboardDto>("/api/group/dashboard", { nonce: group.branches.length });
  return (
    <div className="min-w-0 space-y-6">
      <PageHeader title={group.name} subtitle={`${group.branches.length} of ${group.branchLimit} campuses. Today's figures, added up.`} />
      {dashboard.error ? (
        <ErrorBox error={dashboard.error} onRetry={dashboard.reload} />
      ) : !dashboard.data ? (
        <PageLoader label="Adding up the campuses…" />
      ) : (
        <Dashboard data={dashboard.data} />
      )}
      {group.canManage ? (
        <Manage group={group} reload={reload} />
      ) : (
        <p className="text-sm text-muted">Campuses are added and removed from the head office.</p>
      )}
    </div>
  );
}

function attendance(f: SchoolBranchFiguresDto) {
  return f.attendancePercent === null ? "Not taken" : `${f.attendancePercent}%`;
}

function Dashboard({ data }: { data: SchoolGroupDashboardDto }) {
  const t = data.totals;
  const tiles: [string, string][] = [
    ["Students", t.students.toLocaleString("en-NG")],
    ["Staff", t.staff.toLocaleString("en-NG")],
    ["Attendance today", attendance(t)],
    ["Fees billed this term", money(t.feesBilled)],
    ["Collected", money(t.feesCollected)],
    ["Outstanding", money(t.feesOutstanding)],
  ];
  return (
    <section className="space-y-4" aria-label="Group figures">
      <dl className="grid grid-cols-2 gap-3 md:grid-cols-3">
        {tiles.map(([label, value]) => (
          <Card key={label} className="p-4">
            <dt className="text-xs font-bold text-muted">{label}</dt>
            <dd className="tnum mt-1 text-xl font-bold text-ink">{value}</dd>
          </Card>
        ))}
      </dl>
      {data.hiddenBranches > 0 && (
        <p className="text-sm text-muted">
          {data.hiddenBranches === 1 ? "1 campus is" : `${data.hiddenBranches} campuses are`} left out: suspended, or not yours as proprietor.
        </p>
      )}
      <SectionTitle>By campus</SectionTitle>
      <div className="overflow-x-auto">
        <table className="w-full min-w-[640px] text-sm">
          <thead>
            <tr className="border-b border-rule text-left text-xs text-muted">
              <th className="py-2 pr-3 font-bold">Campus</th>
              <th className="py-2 pr-3 text-right font-bold">Students</th>
              <th className="py-2 pr-3 text-right font-bold">Staff</th>
              <th className="py-2 pr-3 text-right font-bold">Attendance</th>
              <th className="py-2 pr-3 text-right font-bold">Billed</th>
              <th className="py-2 pr-3 text-right font-bold">Collected</th>
              <th className="py-2 text-right font-bold">Outstanding</th>
            </tr>
          </thead>
          <tbody>
            {data.branches.map((b) => (
              <tr key={b.tenantId} className="border-b border-rule">
                <td className="py-2.5 pr-3 font-bold text-ink">
                  {b.name} {b.head && <Badge tone="blazer">Head office</Badge>}
                  {b.figures.term && <span className="block text-xs font-normal text-muted">{b.figures.term}</span>}
                </td>
                <td className="tnum py-2.5 pr-3 text-right">{b.figures.students}</td>
                <td className="tnum py-2.5 pr-3 text-right">{b.figures.staff}</td>
                <td className="tnum py-2.5 pr-3 text-right">{attendance(b.figures)}</td>
                <td className="tnum py-2.5 pr-3 text-right">{money(b.figures.feesBilled)}</td>
                <td className="tnum py-2.5 pr-3 text-right">{money(b.figures.feesCollected)}</td>
                <td className="tnum py-2.5 text-right">{money(b.figures.feesOutstanding)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </section>
  );
}

function Manage({ group, reload }: { group: GroupDto; reload: () => void }) {
  const [adding, setAdding] = useState(false);
  const [removing, setRemoving] = useState<string | null>(null);
  const [dissolving, setDissolving] = useState(false);
  const action = useAction();
  const removeName = group.branches.find((b) => b.tenantId === removing)?.name;

  async function remove() {
    if (!removing) return;
    const r = await action.run(() => api<void>(`/api/group/branches/${removing}`, { method: "DELETE" }));
    if (r.ok) {
      setRemoving(null);
      reload();
    }
  }

  async function dissolve() {
    const r = await action.run(() => api<void>("/api/group", { method: "DELETE" }));
    if (r.ok) {
      setDissolving(false);
      reload();
    }
  }

  return (
    <section className="space-y-3" aria-label="Campuses">
      <SectionTitle action={<Button onClick={() => setAdding(true)}>Add a campus</Button>}>Campuses</SectionTitle>
      {group.branches.length === 0 ? (
        <EmptyState title="No campuses yet" />
      ) : (
        <Card className="divide-y divide-rule">
          {group.branches.map((b) => (
            <div key={b.tenantId} className="flex min-h-12 items-center justify-between gap-3 px-4 py-2.5">
              <p className="min-w-0 text-sm font-bold text-ink">
                {b.name} {b.head && <Badge tone="blazer">Head office</Badge>} {b.status !== "Active" && <Badge tone="brick">{b.status}</Badge>}
              </p>
              {!b.head && (
                <Button variant="ghost" onClick={() => setRemoving(b.tenantId)}>
                  Remove
                </Button>
              )}
            </div>
          ))}
        </Card>
      )}
      <ErrorBox error={action.error} />
      <Button variant="secondary" onClick={() => setDissolving(true)}>
        End the group
      </Button>

      <AddCampus
        open={adding}
        group={group}
        onClose={() => setAdding(false)}
        onDone={() => {
          setAdding(false);
          reload();
        }}
      />
      <Modal
        open={removing !== null}
        title="Remove this campus?"
        onClose={() => setRemoving(null)}
        footer={
          <Button variant="danger" loading={action.busy} onClick={remove}>
            Remove
          </Button>
        }
      >
        <p className="text-sm">{removeName} stays a school of its own, with its students, staff and fees. It just leaves the group&apos;s figures.</p>
      </Modal>
      <Modal
        open={dissolving}
        title="End the group?"
        onClose={() => setDissolving(false)}
        footer={
          <Button variant="danger" loading={action.busy} onClick={dissolve}>
            End the group
          </Button>
        }
      >
        <p className="text-sm">Every campus stays a school of its own. Only the combined figures go.</p>
      </Modal>
    </section>
  );
}

function AddCampus({ open, group, onClose, onDone }: { open: boolean; group: GroupDto; onClose: () => void; onDone: () => void }) {
  const mine = useApi<MyBusinessDto[]>(open ? "/api/me/businesses" : null);
  const joinable = (mine.data ?? []).filter((b) => b.role === "Owner" && !group.branches.some((g) => g.tenantId === b.tenantId));
  const [mode, setMode] = useState<"new" | "existing">("new");
  const [name, setName] = useState("");
  const [copySetup, setCopySetup] = useState(true);
  const [tenantId, setTenantId] = useState("");
  const action = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const body = mode === "new" ? { name, copySetup } : { tenantId };
    const r = await action.run(() => api<GroupDto>("/api/group/branches", { method: "POST", body }));
    if (r.ok) {
      setName("");
      setTenantId("");
      onDone();
    }
  }

  return (
    <Modal open={open} title="Add a campus" onClose={onClose}>
      <form onSubmit={submit} className="space-y-3">
        <Select label="Campus" value={mode} onChange={(e) => setMode(e.target.value === "existing" ? "existing" : "new")}>
          <option value="new">A new campus</option>
          <option value="existing" disabled={joinable.length === 0}>
            A school I already run
          </option>
        </Select>
        {mode === "new" ? (
          <>
            <Input label="Campus name" value={name} onChange={(e) => setName(e.target.value)} placeholder="Hilltop Schools, Lekki" required maxLength={80} />
            <Checkbox checked={copySetup} onChange={setCopySetup} label="Copy this school's levels, classes and subjects" />
            <p className="text-xs text-muted">The new campus starts on the free plan with no students or staff. You stay in this school.</p>
          </>
        ) : (
          <Select label="School" value={tenantId} onChange={(e) => setTenantId(e.target.value)} required>
            <option value="">Choose a school</option>
            {joinable.map((b) => (
              <option key={b.tenantId} value={b.tenantId}>
                {b.name}
              </option>
            ))}
          </Select>
        )}
        <ApiErrorView error={action.error} plan="Premium" />
        <Button type="submit" loading={action.busy}>
          Add campus
        </Button>
      </form>
    </Modal>
  );
}
