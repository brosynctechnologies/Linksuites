"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { money } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { useApi } from "@/lib/use-api";
import type { CareGroupDashboardDto, GroupDto, MyBusinessDto } from "@/lib/types/branches";
import { ApiErrorView, Badge, Button, Card, Checkbox, ErrorBox, Input, Modal, NoAccess, PageHeader, PageLoader, SectionTitle, Select } from "@/components/ui";

/**
 * Wave 4 multi-branch: the medical director's clinics as one group. Each branch is its own clinic (patients, staff, bills, plan); this
 * page adds their figures up and adds or removes branches. The director only; the head office manages, any branch reads. Nothing clinical.
 */
export default function BranchesPage() {
  const { access } = useCare();
  const allowed = access.isDirector && !access.readOnly;
  const group = useApi<GroupDto>(allowed ? "/api/group" : null);
  if (!allowed) return <NoAccess text="Branches are for the medical director." />;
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
      <PageHeader title="Branches" subtitle="Run several clinics under one sign-in. Each branch keeps its own patients, staff and bills; you see them added up here." />
      <Card className="p-5">
        <form onSubmit={submit} className="max-w-md space-y-3">
          <p className="text-sm text-slate-600">This clinic becomes the head office of the group. Groups need the Hospital plan, which takes up to 10 branches.</p>
          <Input label="Group name" value={name} onChange={(e) => setName(e.target.value)} placeholder="Lifeline Clinics" required maxLength={100} />
          <ApiErrorView error={action.error} plan="Hospital" />
          <Button type="submit" loading={action.busy}>
            Start a group
          </Button>
        </form>
      </Card>
    </div>
  );
}

function Group({ group, reload }: { group: GroupDto; reload: () => void }) {
  const dashboard = useApi<CareGroupDashboardDto>("/api/group/dashboard", { nonce: group.branches.length });
  return (
    <div className="min-w-0 space-y-6">
      <PageHeader title={group.name} subtitle={`${group.branches.length} of ${group.branchLimit} branches. Today's and this month's figures, added up.`} />
      {dashboard.error ? (
        <ErrorBox error={dashboard.error} onRetry={dashboard.reload} />
      ) : !dashboard.data ? (
        <PageLoader label="Adding up the branches…" />
      ) : (
        <Dashboard data={dashboard.data} />
      )}
      {group.canManage ? <Manage group={group} reload={reload} /> : <p className="text-sm text-muted">Branches are added and removed from the head office.</p>}
    </div>
  );
}

function Dashboard({ data }: { data: CareGroupDashboardDto }) {
  const t = data.totals;
  const tiles: [string, string][] = [
    ["Patients seen today", t.patientsSeenToday.toLocaleString("en-NG")],
    ["Patients seen this month", t.patientsSeenThisMonth.toLocaleString("en-NG")],
    ["Inpatients now", t.admitted.toLocaleString("en-NG")],
    ["Takings today", money(t.takingsToday)],
    ["Takings this month", money(t.takingsThisMonth)],
    ["Owed by debtors", `${money(t.debtorsOwedMinor)} (${t.debtors})`],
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
          {data.hiddenBranches === 1 ? "1 branch is" : `${data.hiddenBranches} branches are`} left out: suspended, or not directed by you.
        </p>
      )}
      <SectionTitle>By branch</SectionTitle>
      <div className="overflow-x-auto">
        <table className="w-full min-w-[680px] text-sm">
          <thead>
            <tr className="border-b border-rule text-left text-xs text-muted">
              <th className="py-2 pr-3 font-bold">Branch</th>
              <th className="py-2 pr-3 text-right font-bold">Seen today</th>
              <th className="py-2 pr-3 text-right font-bold">This month</th>
              <th className="py-2 pr-3 text-right font-bold">Inpatients</th>
              <th className="py-2 pr-3 text-right font-bold">Takings today</th>
              <th className="py-2 pr-3 text-right font-bold">This month</th>
              <th className="py-2 text-right font-bold">Debtors</th>
            </tr>
          </thead>
          <tbody>
            {data.branches.map((b) => (
              <tr key={b.tenantId} className="border-b border-rule">
                <td className="py-2.5 pr-3 font-bold text-ink">
                  {b.name} {b.head && <Badge tone="scrub">Head office</Badge>}
                </td>
                <td className="tnum py-2.5 pr-3 text-right">{b.figures.patientsSeenToday}</td>
                <td className="tnum py-2.5 pr-3 text-right">{b.figures.patientsSeenThisMonth}</td>
                <td className="tnum py-2.5 pr-3 text-right">{b.figures.admitted}</td>
                <td className="tnum py-2.5 pr-3 text-right">{money(b.figures.takingsToday)}</td>
                <td className="tnum py-2.5 pr-3 text-right">{money(b.figures.takingsThisMonth)}</td>
                <td className="tnum py-2.5 text-right">
                  {money(b.figures.debtorsOwedMinor)} ({b.figures.debtors})
                </td>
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
    <section className="space-y-3" aria-label="Branches">
      <SectionTitle action={<Button onClick={() => setAdding(true)}>Add a branch</Button>}>Branches</SectionTitle>
      <Card className="divide-y divide-rule">
        {group.branches.map((b) => (
          <div key={b.tenantId} className="flex min-h-12 items-center justify-between gap-3 px-4 py-2.5">
            <p className="min-w-0 text-sm font-bold text-ink">
              {b.name} {b.head && <Badge tone="scrub">Head office</Badge>} {b.status !== "Active" && <Badge tone="arterial">{b.status}</Badge>}
            </p>
            {!b.head && (
              <Button variant="ghost" onClick={() => setRemoving(b.tenantId)}>
                Remove
              </Button>
            )}
          </div>
        ))}
      </Card>
      <ErrorBox error={action.error} />
      <Button variant="secondary" onClick={() => setDissolving(true)}>
        End the group
      </Button>

      <AddBranch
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
        title="Remove this branch?"
        onClose={() => setRemoving(null)}
        footer={
          <Button variant="danger" loading={action.busy} onClick={remove}>
            Remove
          </Button>
        }
      >
        <p className="text-sm">{removeName} stays a clinic of its own, with its patients, staff and bills. It just leaves the group&apos;s figures.</p>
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
        <p className="text-sm">Every branch stays a clinic of its own. Only the combined figures go.</p>
      </Modal>
    </section>
  );
}

function AddBranch({ open, group, onClose, onDone }: { open: boolean; group: GroupDto; onClose: () => void; onDone: () => void }) {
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
    <Modal open={open} title="Add a branch" onClose={onClose}>
      <form onSubmit={submit} className="space-y-3">
        <Select label="Branch" value={mode} onChange={(e) => setMode(e.target.value === "existing" ? "existing" : "new")}>
          <option value="new">A new branch</option>
          <option value="existing" disabled={joinable.length === 0}>
            A clinic I already direct
          </option>
        </Select>
        {mode === "new" ? (
          <>
            <Input label="Branch name" value={name} onChange={(e) => setName(e.target.value)} placeholder="Lifeline Clinics, Ikeja" required maxLength={80} />
            <Checkbox checked={copySetup} onChange={setCopySetup} label="Copy this clinic's price list and wards" />
            <p className="text-xs text-muted">The new branch starts on the free plan with no patients, staff or beds. You stay in this clinic.</p>
          </>
        ) : (
          <Select label="Clinic" value={tenantId} onChange={(e) => setTenantId(e.target.value)} required>
            <option value="">Choose a clinic</option>
            {joinable.map((b) => (
              <option key={b.tenantId} value={b.tenantId}>
                {b.name}
              </option>
            ))}
          </Select>
        )}
        <ApiErrorView error={action.error} plan="Hospital" />
        <Button type="submit" loading={action.busy}>
          Add branch
        </Button>
      </form>
    </Modal>
  );
}
