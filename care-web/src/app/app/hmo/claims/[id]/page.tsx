"use client";

import Link from "next/link";
import { useParams, useRouter } from "next/navigation";
import { useState, type FormEvent } from "react";
import { api, downloadFile } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { formatDay, formatStamp, lagosToday, money, plural, toKobo } from "@/lib/format";
import { methodLabel } from "@/lib/inpatient";
import { useAction } from "@/lib/mutate";
import { canHandleHmo } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import { CLAIM_STATUS, monthLabel, nextStatuses, type HmoClaimDto, type HmoClaimStatus } from "@/lib/types/hmo";
import { ApiErrorView, Badge, Button, Card, ErrorBox, Input, NoAccess, Notice, PageHeader, PageLoader, SectionTitle, Select, cx } from "@/components/ui";

/**
 * Wave 4: one HMO claim (the cashier and the medical director). The encounters (patient, member number, date, diagnosis codes, covered
 * services), the PDF and CSV for the HMO, the status moved by hand with a comment, and the HMO's payments. Every open of a claim is written
 * to each patient's access log, since it carries diagnosis codes.
 */
export default function HmoClaimPage() {
  const { id } = useParams<{ id: string }>();
  const router = useRouter();
  const { access } = useCare();
  const allowed = canHandleHmo(access);
  const claim = useApi<HmoClaimDto>(allowed ? `/api/care/hmo/claims/${encodeURIComponent(id)}` : null);
  const files = useAction();
  const discard = useAction();
  const rebill = useAction();
  const [message, setMessage] = useState<string | null>(null);

  if (!allowed) return <NoAccess text="HMO claims are for the cashier and the medical director." />;
  if (claim.error && !claim.data) return <ApiErrorView error={claim.error} onRetry={claim.reload} />;
  if (!claim.data) return <PageLoader />;
  const d = claim.data;
  const c = d.claim;
  const st = CLAIM_STATUS[c.status];
  const name = `claim-${c.providerName.replace(/[^A-Za-z0-9]+/g, "-")}-${c.month.slice(0, 7)}`;

  function updated(next: HmoClaimDto, note: string) {
    claim.setData(next);
    setMessage(note);
  }
  async function remove() {
    if (!window.confirm("Discard this draft claim? Its bills can be claimed again.")) return;
    const res = await discard.run(() => api(`/api/care/hmo/claims/${c.id}`, { method: "DELETE" }));
    if (res.ok) router.push("/app/hmo");
  }
  async function moveToPatient() {
    const count = d.billsToMoveToPatient;
    if (!window.confirm(`Move the HMO portion of ${plural(count, "bill")} to the ${count === 1 ? "patient" : "patients"}? Each patient then owes the whole bill.`)) return;
    const res = await rebill.run(() => api<HmoClaimDto>(`/api/care/hmo/claims/${c.id}/move-to-patient`, { method: "POST" }));
    if (res.ok) updated(res.data, `Moved to the ${count === 1 ? "patient" : "patients"}. ${count === 1 ? "The bill is" : "The bills are"} now the patient's to pay.`);
  }

  return (
    <div className="space-y-5">
      <PageHeader
        back="/app/hmo"
        title={
          <span className="flex flex-wrap items-center gap-3">
            {c.providerName}, {monthLabel(c.month)}
            <Badge tone={st.tone}>{st.label}</Badge>
          </span>
        }
        subtitle={`${plural(c.encounters, "encounter")}. Made ${formatStamp(c.createdAt)}${c.submittedAt ? `, submitted ${formatStamp(c.submittedAt)}` : ""}${d.claimEmail ? `. Claims go to ${d.claimEmail}` : ""}.`}
        action={
          <>
            <Button variant="secondary" loading={files.busy} onClick={() => files.run(() => downloadFile(`/api/care/hmo/claims/${c.id}/claim.pdf`, `${name}.pdf`))}>
              PDF
            </Button>
            <Button variant="secondary" loading={files.busy} onClick={() => files.run(() => downloadFile(`/api/care/hmo/claims/${c.id}/claim.csv`, `${name}.csv`))}>
              CSV
            </Button>
            {c.status === "Draft" && (
              <Button variant="danger" loading={discard.busy} onClick={remove}>
                Discard draft
              </Button>
            )}
          </>
        }
      />
      {message && <Notice tone="success">{message}</Notice>}
      <ErrorBox error={files.error ?? discard.error} />
      <p className="text-sm text-muted">The claim shows diagnosis codes. Each time it is opened or downloaded, it is written to the patients&apos; access logs.</p>

      <dl className="tnum grid grid-cols-2 gap-2 sm:grid-cols-4">
        {(
          [
            ["Claimed", c.totalMinor],
            ["Paid by the HMO", c.paidMinor],
            ["Written off", c.writtenOffMinor],
            ["Outstanding", c.outstandingMinor],
          ] as [string, number][]
        ).map(([label, value]) => (
          <div key={label} className={cx("rounded-control border bg-surface px-3 py-2", label === "Outstanding" && value > 0 ? "border-arterial/50" : "border-rule")}>
            <dt className="text-xs text-muted">{label}</dt>
            <dd className="display text-lg font-bold text-ink">{money(value)}</dd>
          </div>
        ))}
      </dl>

      {d.billsToMoveToPatient > 0 && (
        <Notice tone="warning">
          <p>
            The HMO rejected this claim, so {plural(d.billsToMoveToPatient, "bill")} still {d.billsToMoveToPatient === 1 ? "shows" : "show"} an HMO portion
            nobody will pay. Move {d.billsToMoveToPatient === 1 ? "it" : "them"} to the patient, or split the bill again if you will claim it afresh.
          </p>
          <Button className="mt-2" variant="secondary" loading={rebill.busy} onClick={moveToPatient}>
            Move the HMO portions to the patients
          </Button>
        </Notice>
      )}
      <ErrorBox error={rebill.error} />
      {nextStatuses(c).length > 0 && (
        <StatusForm key={`${c.status}-${c.paidMinor}`} claim={d} onDone={(n) => updated(n, `Marked ${CLAIM_STATUS[n.claim.status].label.toLowerCase()}.`)} />
      )}
      {(c.status === "Submitted" || c.status === "PartPaid") && (
        <PaymentForm claim={d} onDone={(n) => updated(n, "Payment recorded. Move the status when the HMO has finished paying.")} />
      )}

      <Card className="space-y-3">
        <SectionTitle>Encounters</SectionTitle>
        <ul className="divide-y divide-rule-soft text-sm">
          {d.lines.map((l) => (
            <li key={l.id} className="space-y-1 py-3">
              <p className="flex flex-wrap items-baseline gap-x-3">
                <Link href={`/app/patients/${l.patientId}`} className="font-bold text-ink hover:underline">
                  {l.patientName}
                </Link>
                <span className="tnum text-xs text-muted">{l.patientNumber}</span>
                <span className="tnum text-xs">Member {l.memberNumber || "not recorded"}{l.scheme ? `, ${l.scheme}` : ""}</span>
                <span className="tnum ml-auto font-bold">{money(l.amountMinor)}</span>
              </p>
              <p className="tnum text-xs text-muted">
                {formatDay(l.serviceDate)},{" "}
                <Link href={`/app/bills/${l.billId}`} className="hover:underline">
                  {l.billNumber}
                </Link>
                {l.diagnosisCodes.length > 0 ? `. Codes ${l.diagnosisCodes.join(", ")}` : ". No coded diagnosis"}
              </p>
              <ul className="tnum text-xs text-slate-700">
                {l.services.map((s, i) => (
                  <li key={i} className="flex gap-2">
                    <span className="min-w-0 flex-1">
                      {s.quantity} × {s.description}
                    </span>
                    <span>{money(s.hmoMinor)} of {money(s.amountMinor)}</span>
                  </li>
                ))}
              </ul>
            </li>
          ))}
        </ul>
      </Card>

      {d.payments.length > 0 && (
        <Card className="space-y-3">
          <SectionTitle>Payments from the HMO</SectionTitle>
          <ul className="divide-y divide-rule-soft text-sm">
            {d.payments.map((p) => (
              <li key={p.id} className="flex flex-wrap gap-x-3 py-2">
                <span className="tnum font-bold">{money(p.amountMinor)}</span>
                <span>{methodLabel(p.method)}</span>
                <span className="tnum text-muted">
                  {formatDay(p.receivedOn)}
                  {p.reference && `, ref ${p.reference}`}, by {p.recordedByName}
                </span>
              </li>
            ))}
          </ul>
        </Card>
      )}

      {d.events.length > 0 && (
        <Card className="space-y-3">
          <SectionTitle>History</SectionTitle>
          <ul className="divide-y divide-rule-soft text-sm">
            {d.events.map((e, i) => (
              <li key={i} className="py-2">
                <p>
                  <span className="font-bold">{CLAIM_STATUS[e.to].label}</span>{" "}
                  <span className="text-muted">
                    {formatStamp(e.at)}, {e.byName}
                  </span>
                </p>
                {e.comment && <p className="text-slate-700">{e.comment}</p>}
              </li>
            ))}
          </ul>
        </Card>
      )}
    </div>
  );
}

function StatusForm({ claim, onDone }: { claim: HmoClaimDto; onDone: (c: HmoClaimDto) => void }) {
  const options = nextStatuses(claim.claim);
  const [status, setStatus] = useState<HmoClaimStatus>(options[0]);
  const [comment, setComment] = useState("");
  const { busy, error, run } = useAction();
  const closing = status === "Paid" || status === "Rejected";
  const writeOff = claim.claim.totalMinor - claim.claim.paidMinor;

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (closing && writeOff > 0 && !window.confirm(`Close the claim as ${CLAIM_STATUS[status].label.toLowerCase()}? ${money(writeOff)} not paid by the HMO is written off.`)) return;
    const res = await run(() => api<HmoClaimDto>(`/api/care/hmo/claims/${claim.claim.id}/status`, { method: "POST", body: { status, comment: comment.trim() || null } }));
    if (res.ok) {
      setComment("");
      onDone(res.data);
    }
  }

  return (
    <Card className="space-y-3">
      <SectionTitle>Move the status</SectionTitle>
      <form onSubmit={submit} className="grid gap-3 sm:grid-cols-[12rem_minmax(0,1fr)_auto] sm:items-end">
        <Select label="New status" value={status} onChange={(e) => setStatus(e.target.value as HmoClaimStatus)} error={error?.field("status")}>
          {options.map((s) => (
            <option key={s} value={s}>
              {CLAIM_STATUS[s].label}
            </option>
          ))}
        </Select>
        <Input label="Comment" maxLength={500} value={comment} onChange={(e) => setComment(e.target.value)} error={error?.field("comment")} hint={
            status === "Paid" && writeOff > 0
              ? `Required: why ${money(writeOff)} is written off.`
              : claim.claim.paidMinor > 0
                ? "The HMO has paid part of this claim, so it can't be rejected: close it as paid and say why the rest is written off."
                : "Such as how it was sent, or why the HMO rejected it."
          }
        />
        <Button type="submit" loading={busy}>
          Save
        </Button>
      </form>
      <ErrorBox error={error && !error.field("status") && !error.field("comment") ? error : null} />
    </Card>
  );
}

function PaymentForm({ claim, onDone }: { claim: HmoClaimDto; onDone: (c: HmoClaimDto) => void }) {
  const outstanding = claim.claim.totalMinor - claim.claim.paidMinor;
  const [amount, setAmount] = useState("");
  const [receivedOn, setReceivedOn] = useState(lagosToday());
  const [method, setMethod] = useState<"Transfer" | "Cash" | "Pos">("Transfer");
  const [reference, setReference] = useState("");
  const [amountError, setAmountError] = useState<string | null>(null);
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const kobo = toKobo(amount);
    if (kobo === null || kobo <= 0) return setAmountError("Enter the amount in naira.");
    setAmountError(null);
    const res = await run(() =>
      api<HmoClaimDto>(`/api/care/hmo/claims/${claim.claim.id}/payments`, {
        method: "POST",
        body: { amountMinor: kobo, receivedOn, method, reference: reference.trim() || null },
      }),
    );
    if (res.ok) {
      setAmount("");
      setReference("");
      onDone(res.data);
    }
  }

  return (
    <Card className="space-y-3">
      <SectionTitle>Record the HMO&apos;s payment</SectionTitle>
      <form onSubmit={submit} className="grid gap-3 sm:grid-cols-4 sm:items-end">
        <Input label="Amount (naira)" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} error={amountError ?? error?.field("amountMinor")} hint={`Up to ${money(outstanding)}.`} />
        <Input label="Received on" type="date" max={lagosToday()} value={receivedOn} onChange={(e) => setReceivedOn(e.target.value)} error={error?.field("receivedOn")} />
        <Select label="Method" value={method} onChange={(e) => setMethod(e.target.value as "Transfer" | "Cash" | "Pos")} error={error?.field("method")}>
          <option value="Transfer">Bank transfer</option>
          <option value="Cash">Cash</option>
          <option value="Pos">POS</option>
        </Select>
        <Input label="Reference" maxLength={100} value={reference} onChange={(e) => setReference(e.target.value)} error={error?.field("reference")} />
        <div className="sm:col-span-4">
          <Button type="submit" loading={busy} disabled={!amount.trim()}>
            Record payment
          </Button>
        </div>
      </form>
      <ErrorBox error={error && !["amountMinor", "receivedOn", "method", "reference"].some((f) => error.field(f)) ? error : null} />
    </Card>
  );
}
