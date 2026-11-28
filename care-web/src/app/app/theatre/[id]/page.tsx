"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { formatDay, money } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { canSeeTheatre, canWriteOperationNote } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import type { PriceItemDto } from "@/lib/types";
import { PROCEDURE_STATUS, type ChecklistPhaseDto, type OperationNoteDto, type ProcedureChargeDto, type ProcedureDto } from "@/lib/types/theatre";
import { lagosTime } from "@/components/check-in";
import { EmergencyReason, useClinicalRead } from "@/components/emergency-reason";
import { ApiErrorView, Badge, Button, Card, Checkbox, ErrorBox, Input, NoAccess, Notice, PageHeader, PageLoader, SectionTitle, Textarea, Wristband } from "@/components/ui";

const lagosDate = new Intl.DateTimeFormat("en-CA", { timeZone: "Africa/Lagos" });

type Send =(path: string, method: "POST" | "PUT", body?: unknown) => Promise<ProcedureDto>;

/**
 * Wave 4: one procedure (clinical; a logged open): the booking and team, the WHO checklist ticked by named staff in order, the operation
 * note (the surgeon's or the director's, signed and then final), completion (which charges the bill) and cancellation.
 */
export default function ProcedurePage() {
  const { id } = useParams<{ id: string }>();
  const { me, access } = useCare();
  const allowed = canSeeTheatre(access);
  const read = useClinicalRead<ProcedureDto>(allowed ? `/api/care/theatre/procedures/${encodeURIComponent(id)}` : null);
  const complete = useAction();
  const cancel = useAction();
  const [cancelReason, setCancelReason] = useState("");
  const [cancelling, setCancelling] = useState(false);
  const [skipped, setSkipped] = useState<ProcedureChargeDto[]>([]);
  const { gate } = read;

  if (!allowed) return <NoAccess text="Theatre is for doctors, nurses and the medical director." />;
  if (gate.kind === "loading") return <PageLoader />;
  if (gate.kind === "reason") return <EmergencyReason onSubmit={read.submitReason} back="/app/theatre" />;
  if (gate.kind === "error") return <ApiErrorView error={gate.error} onRetry={read.reload} />;
  const p = gate.data;
  const writable = !access.readOnly;
  const send: Send = async (path, method, body) => {
    const data = await read.run((headers) => api<ProcedureDto>(`/api/care/theatre/procedures/${p.id}${path}`, { method, body, headers }));
    read.setData(() => data);
    return data;
  };
  const isSurgeon = access.isDirector || p.surgeon.userId === me.userId;
  const status = PROCEDURE_STATUS[p.status];

  return (
    <div className="space-y-5">
      {read.dialog}
      <PageHeader back="/app/theatre" title={p.procedureName} subtitle={`${formatDay(lagosDate.format(new Date(p.start)))},${lagosTime(p.start)}–${lagosTime(p.end)} in ${p.roomName}`} action={<Badge tone={status.tone}>{status.label}</Badge>} />

      <Card className="space-y-2 text-sm">
        <p className="flex flex-wrap items-center gap-2">
          <Wristband number={p.patientNumber} />
          <Link href={`/app/patients/${p.patientId}`} className="font-bold text-scrub hover:underline">
            {p.patientName}
          </Link>
        </p>
        <p>
          <span className="text-muted">Surgeon</span> {p.surgeon.name}
          {p.anaesthetist && (
            <>
              {" "}
              · <span className="text-muted">Anaesthetist</span> {p.anaesthetist.name}
            </>
          )}
          {p.scrubNurse && (
            <>
              {" "}
              · <span className="text-muted">Scrub nurse</span> {p.scrubNurse.name}
            </>
          )}
        </p>
        {p.assistants.length > 0 && (
          <p>
            <span className="text-muted">Assistants</span> {p.assistants.map((a) => a.name).join(", ")}
          </p>
        )}
        {p.charges.length > 0 && (
          <p>
            <span className="text-muted">Charges</span> {p.charges.map((c) => `${c.name} (${money(c.priceMinor)})`).join(", ")}
          </p>
        )}
        <p className="text-xs text-muted">Booked by {p.bookedByName}.</p>
        {p.cancelReason && <Notice tone="warning">Cancelled: {p.cancelReason}</Notice>}
        {p.billId && (
          <p>
            Charged on{" "}
            <Link href={`/app/bills/${p.billId}`} className="font-bold text-scrub hover:underline">
              the bill
            </Link>
            .
          </p>
        )}
      </Card>

      {p.status !== "Cancelled" &&
        p.checklist.map((phase) => <Phase key={phase.phase} phase={phase} locked={!writable || p.status === "Done"} send={send} />)}

      {(p.status === "InProgress" || p.status === "Done") && (
        <OperationNote note={p.operationNote} editable={writable && canWriteOperationNote(access) && isSurgeon} send={send} />
      )}

      {skipped.length > 0 && (
        <Notice tone="warning">
          Not charged (no longer on the active price list): {skipped.map((c) => c.name || "a removed item").join(", ")}. Add them to the bill by hand if they apply.
        </Notice>
      )}

      {writable && (p.status === "Booked" || p.status === "InProgress") && <Charges key={`${p.admissionId}-${p.visitId}-${p.charges.map((c) => c.priceItemId).join()}`} p={p} send={send} />}

      {writable && p.status === "InProgress" && (
        <Card className="space-y-2">
          <SectionTitle>Complete</SectionTitle>
          <p className="text-sm text-slate-700">Once the sign out is ticked and the operation note is signed, completing the procedure charges it to the bill.</p>
          <ErrorBox error={complete.error} />
          <Button
            loading={complete.busy}
            onClick={async () => {
              const res = await complete.run(() => send("/complete", "POST"));
              if (res.ok) setSkipped(res.data.skippedCharges ?? []);
            }}
          >
            Complete the procedure
          </Button>
        </Card>
      )}

      {writable && p.status === "Booked" && (
        <Card className="space-y-2">
          {cancelling ? (
            <form
              className="space-y-2"
              onSubmit={async (e: FormEvent) => {
                e.preventDefault();
                const res = await cancel.run(() => send("/cancel", "POST", { reason: cancelReason }));
                if (res.ok) setCancelling(false);
              }}
            >
              <Input label="Why is it cancelled?" maxLength={500} value={cancelReason} onChange={(e) => setCancelReason(e.target.value)} error={cancel.error?.field("reason")} />
              <ErrorBox error={cancel.error && !cancel.error.field("reason") ? cancel.error : null} />
              <div className="flex gap-2">
                <Button type="submit" variant="secondary" loading={cancel.busy} disabled={!cancelReason.trim()}>
                  Cancel the procedure
                </Button>
                <Button variant="ghost" onClick={() => setCancelling(false)}>
                  Keep it
                </Button>
              </div>
            </form>
          ) : (
            <Button variant="ghost" onClick={() => setCancelling(true)}>
              Cancel this booking
            </Button>
          )}
        </Card>
      )}
    </div>
  );
}

/**
 * Wave 4 review: the charges and the bill link change while the procedure is booked or in progress, so a final bill or an item taken off
 * the price list never leaves completion stuck. Without a link, completion uses the current admission, else the open visit on the
 * procedure's day.
 */
function Charges({ p, send }: { p: ProcedureDto; send: Send }) {
  const prices = useApi<PriceItemDto[]>("/api/care/price-list");
  const [charges, setCharges] = useState<string[]>(p.charges.map((c) => c.priceItemId));
  const [keepLink, setKeepLink] = useState(true);
  const save = useAction();
  const linked = p.admissionId !== null || p.visitId !== null;
  if (prices.error) return <ApiErrorView error={prices.error} onRetry={prices.reload} />;
  if (!prices.data) return null;
  const items = prices.data.filter((i) => i.category === "Procedure" && (i.active || charges.includes(i.id)));
  return (
    <Card className="space-y-3">
      <SectionTitle>Charges and bill</SectionTitle>
      <div className="grid gap-2 sm:grid-cols-2">
        {items.map((i) => (
          <Checkbox
            key={i.id}
            label={`${i.name} (${money(i.priceMinor)})${i.active ? "" : ", no longer on the price list"}`}
            checked={charges.includes(i.id)}
            onChange={(on) => setCharges(on ? [...charges, i.id] : charges.filter((x) => x !== i.id))}
          />
        ))}
      </div>
      {save.error?.field("priceItemIds") && <p className="text-xs text-arterial">{save.error.field("priceItemIds")}</p>}
      {linked && (
        <Checkbox
          label={`Charge the linked ${p.admissionId ? "admission" : "visit"} (untick to use the current admission, else the open visit on the procedure's day)`}
          checked={keepLink}
          onChange={setKeepLink}
        />
      )}
      <ErrorBox error={save.error && !save.error.field("priceItemIds") ? save.error : null} />
      <Button
        variant="secondary"
        loading={save.busy}
        onClick={() =>
          save.run(() =>
            send("/charges", "PUT", {
              admissionId: keepLink ? p.admissionId : null,
              visitId: keepLink ? p.visitId : null,
              priceItemIds: charges.filter((id) => prices.data!.some((i) => i.id === id && i.active)),
            }),
          )
        }
      >
        Save charges
      </Button>
    </Card>
  );
}

function Phase({ phase, locked, send }: { phase: ChecklistPhaseDto; locked: boolean; send: Send }) {
  const tick = useAction();
  return (
    <Card>
      <SectionTitle action={phase.complete ? <Badge tone="pass">Complete</Badge> : undefined}>{phase.label}</SectionTitle>
      <ul className="divide-y divide-rule-soft text-sm">
        {phase.items.map((i) => (
          <li key={i.key} className="flex flex-wrap items-center gap-3 py-2">
            <span className="min-w-0 flex-1 text-ink">{i.label}</span>
            {i.tickedAt ? (
              <span className="text-xs text-muted">
                Ticked by {i.tickedByName}, {lagosTime(i.tickedAt)}
              </span>
            ) : (
              !locked && (
                <Button variant="secondary" className="min-h-9 px-3" loading={tick.busy} onClick={() => tick.run(() => send("/checklist", "POST", { item: i.key }))}>
                  Tick
                </Button>
              )
            )}
          </li>
        ))}
      </ul>
      {tick.error && <ErrorBox error={tick.error} />}
    </Card>
  );
}

function OperationNote({ note, editable, send }: { note: OperationNoteDto | null; editable: boolean; send: Send }) {
  const [findings, setFindings] = useState(note?.findings ?? "");
  const [procedureDone, setProcedureDone] = useState(note?.procedureDone ?? "");
  const [complications, setComplications] = useState(note?.complications ?? "");
  const [bloodLoss, setBloodLoss] = useState(note?.bloodLossMl?.toString() ?? "");
  const [postOp, setPostOp] = useState(note?.postOpInstructions ?? "");
  const save = useAction();
  const sign = useAction();
  const signed = note?.status === "Signed";

  if (signed || !editable) {
    if (!note) return <Card><SectionTitle>Operation note</SectionTitle><p className="text-sm text-muted">Not written yet.</p></Card>;
    return (
      <Card className="space-y-2 text-sm">
        <SectionTitle action={<Badge tone={signed ? "pass" : "neutral"}>{signed ? "Signed" : "Draft"}</Badge>}>Operation note</SectionTitle>
        {[
          ["Findings", note.findings],
          ["Procedure done", note.procedureDone],
          ["Complications", note.complications],
          ["Estimated blood loss", note.bloodLossMl !== null ? `${note.bloodLossMl} ml` : null],
          ["Post-op instructions", note.postOpInstructions],
        ].map(([label, value]) => value && (
          <div key={label}>
            <p className="text-xs font-bold text-muted">{label}</p>
            <p className="whitespace-pre-wrap text-ink">{value}</p>
          </div>
        ))}
        <p className="text-xs text-muted">Surgeon {note.surgeonName}. Written by {note.writtenByName}.</p>
      </Card>
    );
  }

  const body = () => ({ findings, procedureDone, complications, bloodLossMl: bloodLoss.trim() === "" ? null : Number(bloodLoss), postOpInstructions: postOp });
  return (
    <Card className="space-y-3">
      <SectionTitle action={note && <Badge>Draft</Badge>}>Operation note</SectionTitle>
      <Textarea label="Findings" rows={3} maxLength={4000} value={findings} onChange={(e) => setFindings(e.target.value)} error={save.error?.field("findings")} />
      <Textarea label="Procedure done" rows={3} maxLength={4000} value={procedureDone} onChange={(e) => setProcedureDone(e.target.value)} error={save.error?.field("procedureDone")} />
      <Textarea label="Complications" rows={2} maxLength={4000} value={complications} onChange={(e) => setComplications(e.target.value)} error={save.error?.field("complications")} />
      <Input label="Estimated blood loss (ml)" inputMode="numeric" value={bloodLoss} onChange={(e) => setBloodLoss(e.target.value)} error={save.error?.field("bloodLossMl")} />
      <Textarea label="Post-op instructions" rows={3} maxLength={4000} value={postOp} onChange={(e) => setPostOp(e.target.value)} error={save.error?.field("postOpInstructions")} />
      <ErrorBox error={save.error && !["findings", "procedureDone", "complications", "bloodLossMl", "postOpInstructions"].some((f) => save.error?.field(f)) ? save.error : sign.error} />
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" loading={save.busy} onClick={() => save.run(() => send("/operation-note", "PUT", body()))}>
          Save draft
        </Button>
        <Button
          loading={sign.busy}
          onClick={async () => {
            const saved = await save.run(() => send("/operation-note", "PUT", body()));
            if (saved.ok && window.confirm("Sign the operation note? A signed note can't be changed.")) await sign.run(() => send("/operation-note/sign", "POST"));
          }}
        >
          Save and sign
        </Button>
      </div>
    </Card>
  );
}
