"use client";

import { useState, type FormEvent } from "react";
import { ApiErrorView, Button, Card, EmptyState, ErrorBox, Modal, PageHeader, PageLoader, RuledSheet } from "@/components/ui";
import { ExeatBadge, ExeatFields, lagosInstant } from "@/components/exeat";
import { api } from "@/lib/api";
import { formatStamp } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { useApi } from "@/lib/use-api";
import type { ChildHostelDto } from "@/lib/types/operations";
import { ChildGate, money, useChild, useChildPath } from "../_shared";

export default function ParentHostelPage() {
  return (
    <ChildGate>
      <Hostel />
    </ChildGate>
  );
}

function Hostel() {
  const { child } = useChild();
  const path = useChildPath("/hostel");
  const { data, error, reload } = useApi<ChildHostelDto>(path);
  const [asking, setAsking] = useState(false);
  const cancel = useAction();

  async function withdraw(id: string) {
    if (!child || !window.confirm("Withdraw this exeat request?")) return;
    if ((await cancel.run(() => api(`/api/parent/children/${child.studentId}/exeats/${id}/cancel`, { method: "POST" }))).ok) reload();
  }

  return (
    <div className="space-y-5">
      <PageHeader
        title="Hostel"
        subtitle={child ? `${child.name}'s boarding and exeats` : undefined}
        action={data?.bed ? <Button onClick={() => setAsking(true)}>Ask for an exeat</Button> : undefined}
      />
      {error && <ApiErrorView error={error} onRetry={reload} />}
      {!data && !error && <PageLoader />}
      {data && !data.bed && <EmptyState title="Not boarding this term" text="Your child has no hostel bed this term. Exeats are for boarders." />}
      {data?.bed && (
        <Card>
          <p className="text-sm text-muted">{data.termName}</p>
          <p className="font-bold text-ink">
            {data.hostel}, room {data.room}, bed {data.bed}
          </p>
          {data.feeMinor ? <p className="text-sm text-muted">Hostel fee {money(data.feeMinor)} this term, on the fee invoice.</p> : null}
        </Card>
      )}
      <ErrorBox error={cancel.error} />
      {data && data.exeats.length > 0 && (
        <section aria-labelledby="exeats" className="space-y-3">
          <h2 id="exeats" className="slab text-xl font-bold text-ink">
            Exeat requests
          </h2>
          <RuledSheet label="Exeat requests">
            {data.exeats.map((x) => (
              <li key={x.id} className="ruled-pad flex flex-wrap items-start justify-between gap-3 py-3 text-sm">
                <div className="min-w-0">
                  <p className="tnum flex flex-wrap items-center gap-2 font-bold text-ink">
                    {formatStamp(x.leaveAt)} to {formatStamp(x.returnAt)} <ExeatBadge status={x.status} />
                  </p>
                  <p className="break-words">{x.reason}</p>
                  {x.decisionNote && <p className="text-muted">Note from the school: {x.decisionNote}</p>}
                </div>
                {x.status === "Pending" && (
                  <Button variant="ghost" className="px-2.5" onClick={() => withdraw(x.id)}>
                    Withdraw
                  </Button>
                )}
              </li>
            ))}
          </RuledSheet>
        </section>
      )}
      {asking && child && (
        <AskDialog
          studentId={child.studentId}
          onClose={() => setAsking(false)}
          onDone={() => {
            setAsking(false);
            reload();
          }}
        />
      )}
    </div>
  );
}

function AskDialog({ studentId, onClose, onDone }: { studentId: string; onClose: () => void; onDone: () => void }) {
  const [leaveAt, setLeaveAt] = useState("");
  const [returnAt, setReturnAt] = useState("");
  const [reason, setReason] = useState("");
  const { busy, error, run } = useAction();
  async function submit(e: FormEvent) {
    e.preventDefault();
    const body = { leaveAt: lagosInstant(leaveAt), returnAt: lagosInstant(returnAt), reason };
    if ((await run(() => api(`/api/parent/children/${studentId}/exeats`, { method: "POST", body }))).ok) onDone();
  }
  return (
    <Modal open title="Ask for an exeat" onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        <ExeatFields leaveAt={leaveAt} setLeaveAt={setLeaveAt} returnAt={returnAt} setReturnAt={setReturnAt} reason={reason} setReason={setReason} error={error} />
        <p className="text-sm text-muted">The house master decides, and you are told by email and in the app.</p>
        <ErrorBox error={error && !["leaveAt", "returnAt", "reason"].some((f) => error.field(f)) ? error : null} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy}>
            Send request
          </Button>
        </div>
      </form>
    </Modal>
  );
}
