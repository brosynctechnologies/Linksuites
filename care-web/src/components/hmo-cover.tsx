"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { formatDay } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { qs, useApi } from "@/lib/use-api";
import type { HmoCoverDto, HmoProviderDto } from "@/lib/types/hmo";
import { Badge, Button, Card, Checkbox, ErrorBox, Input, SectionTitle, Select } from "./ui";

/**
 * Wave 4: the patient's HMO cover (the front desk, the cashier and leadership). Each open of this card is written to the patient's access
 * log, since the member number is an identifier.
 */
export function HmoCover({ patientId }: { patientId: string }) {
  const cover = useApi<HmoCoverDto | null>(`/api/care/patients/${encodeURIComponent(patientId)}/hmo-cover`);
  const [editing, setEditing] = useState(false);
  const remove = useAction();
  const c = cover.data ?? null;

  async function clear() {
    if (!window.confirm("Remove this patient's HMO cover? Bills already split keep their split.")) return;
    const res = await remove.run(() => api(`/api/care/patients/${encodeURIComponent(patientId)}/hmo-cover`, { method: "DELETE" }));
    if (res.ok) cover.setData(null);
  }

  return (
    <Card>
      <SectionTitle
        action={
          !editing && (
            <Button variant="ghost" className="-mr-2 px-2.5" onClick={() => setEditing(true)}>
              {c ? "Change" : "Add cover"}
            </Button>
          )
        }
      >
        HMO cover
      </SectionTitle>
      {cover.error && <ErrorBox error={cover.error} onRetry={cover.reload} />}
      {editing ? (
        <CoverForm
          patientId={patientId}
          cover={c}
          onCancel={() => setEditing(false)}
          onSaved={(next) => {
            cover.setData(next);
            setEditing(false);
          }}
        />
      ) : cover.data === undefined ? null : c ? (
        <div className="space-y-1 text-sm">
          <p className="flex flex-wrap items-center gap-2">
            <span className="font-bold text-ink">{c.providerName}</span>
            <span>{c.scheme}</span>
            {c.expired && <Badge tone="arterial">Expired</Badge>}
          </p>
          <p className="tnum">
            Member {c.memberNumber}, {c.principal ? "principal" : `dependant of ${c.principalName ?? "the principal"}`}
            {c.expiresOn && `, ${c.expired ? "expired" : "expires"} ${formatDay(c.expiresOn)}`}
          </p>
          <Button variant="ghost" className="-ml-2.5 min-h-9 px-2.5 text-arterial" loading={remove.busy} onClick={clear}>
            Remove cover
          </Button>
          <ErrorBox error={remove.error} />
        </div>
      ) : (
        <p className="text-sm text-muted">No HMO cover recorded. The patient pays their bills.</p>
      )}
    </Card>
  );
}

function CoverForm({ patientId, cover, onCancel, onSaved }: { patientId: string; cover: HmoCoverDto | null; onCancel: () => void; onSaved: (c: HmoCoverDto) => void }) {
  const providers = useApi<HmoProviderDto[]>(`/api/care/hmo/providers${qs({ active: true })}`);
  const [providerId, setProviderId] = useState(cover?.providerId ?? "");
  const [scheme, setScheme] = useState(cover?.scheme ?? "");
  const [memberNumber, setMemberNumber] = useState(cover?.memberNumber ?? "");
  const [expiresOn, setExpiresOn] = useState(cover?.expiresOn ?? "");
  const [principal, setPrincipal] = useState(cover?.principal ?? true);
  const [principalName, setPrincipalName] = useState(cover?.principalName ?? "");
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const res = await run(() =>
      api<HmoCoverDto>(`/api/care/patients/${encodeURIComponent(patientId)}/hmo-cover`, {
        method: "PUT",
        body: { providerId: providerId || null, scheme, memberNumber, expiresOn: expiresOn || null, principal, principalName: principal ? null : principalName },
      }),
    );
    if (res.ok) onSaved(res.data);
  }

  return (
    <form onSubmit={submit} className="space-y-3">
      <div className="grid gap-3 sm:grid-cols-2">
        <Select label="HMO" value={providerId} onChange={(e) => setProviderId(e.target.value)} error={error?.field("providerId")}>
          <option value="">Choose the HMO</option>
          {(providers.data ?? []).map((p) => (
            <option key={p.id} value={p.id}>
              {p.name}
            </option>
          ))}
        </Select>
        <Input label="Plan" maxLength={80} value={scheme} onChange={(e) => setScheme(e.target.value)} error={error?.field("scheme")} />
        <Input label="Member number" maxLength={60} value={memberNumber} onChange={(e) => setMemberNumber(e.target.value)} error={error?.field("memberNumber")} />
        <Input label="Expires on" type="date" value={expiresOn} onChange={(e) => setExpiresOn(e.target.value)} error={error?.field("expiresOn")} />
      </div>
      <Checkbox checked={principal} onChange={setPrincipal} label="The patient is the principal member" />
      {!principal && (
        <Input label="Principal member's name" maxLength={120} value={principalName} onChange={(e) => setPrincipalName(e.target.value)} error={error?.field("principalName")} />
      )}
      <ErrorBox error={error && !["providerId", "scheme", "memberNumber", "expiresOn", "principalName"].some((f) => error.field(f)) ? error : null} />
      <div className="flex gap-2">
        <Button type="submit" loading={busy} disabled={!providerId || !scheme.trim() || !memberNumber.trim()}>
          Save cover
        </Button>
        <Button variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  );
}
