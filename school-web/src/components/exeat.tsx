"use client";

import { Badge, Input, Textarea, type BadgeTone } from "@/components/ui";
import type { ExeatStatus } from "@/lib/types/operations";

const EXEAT_TONE: Record<ExeatStatus, BadgeTone> = { Pending: "crest", Approved: "pass", Declined: "brick", Cancelled: "neutral" };
const EXEAT_WORD: Record<ExeatStatus, string> = { Pending: "Waiting", Approved: "Approved", Declined: "Declined", Cancelled: "Withdrawn" };

export function ExeatBadge({ status }: { status: ExeatStatus }) {
  return <Badge tone={EXEAT_TONE[status]}>{EXEAT_WORD[status]}</Badge>;
}

/** "2026-11-27T16:00" in Lagos (from a datetime-local input) as an ISO instant, or null when incomplete. */
export function lagosInstant(local: string): string | null {
  return /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}$/.test(local) ? `${local}:00+01:00` : null;
}

export function ExeatFields(props: {
  leaveAt: string;
  setLeaveAt: (v: string) => void;
  returnAt: string;
  setReturnAt: (v: string) => void;
  reason: string;
  setReason: (v: string) => void;
  error: { field: (f: string) => string | undefined } | null;
}) {
  return (
    <>
      <div className="grid gap-4 sm:grid-cols-2">
        <Input label="Leaving" type="datetime-local" value={props.leaveAt} onChange={(e) => props.setLeaveAt(e.target.value)} error={props.error?.field("leaveAt")} required />
        <Input label="Back by" type="datetime-local" value={props.returnAt} onChange={(e) => props.setReturnAt(e.target.value)} error={props.error?.field("returnAt")} required />
      </div>
      <Textarea label="Reason" rows={3} value={props.reason} onChange={(e) => props.setReason(e.target.value)} error={props.error?.field("reason")} required />
    </>
  );
}
