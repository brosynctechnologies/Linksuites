"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useCare } from "@/lib/care-me";
import { useAction } from "@/lib/mutate";
import { canHandleHmo } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import type { HmoProviderDto } from "@/lib/types/hmo";
import { ApiErrorView, Badge, Button, Card, Checkbox, EmptyState, ErrorBox, Input, PageHeader, PageLoader, SectionTitle, Textarea } from "@/components/ui";

/**
 * Wave 4: the clinic's HMOs: name, contact, the email claims go to and the clinic's notes on the tariff. Every member reads the list (the
 * desk picks one for a patient's cover); the cashier and the medical director add and edit.
 */
export default function HmoProvidersPage() {
  const { access } = useCare();
  const canEdit = canHandleHmo(access);
  const list = useApi<HmoProviderDto[]>("/api/care/hmo/providers");
  const [editing, setEditing] = useState<HmoProviderDto | "new" | null>(null);

  if (list.error && !list.data) return <ApiErrorView error={list.error} onRetry={list.reload} />;
  if (!list.data) return <PageLoader />;

  return (
    <div className="space-y-5">
      <PageHeader
        title="HMOs"
        subtitle="The HMOs your patients are covered by. One generic claim file works for each."
        action={canEdit && editing === null && <Button onClick={() => setEditing("new")}>Add an HMO</Button>}
      />
      {editing && (
        <ProviderForm
          provider={editing === "new" ? null : editing}
          onCancel={() => setEditing(null)}
          onSaved={() => {
            setEditing(null);
            list.reload();
          }}
        />
      )}
      {list.data.length === 0 ? (
        <EmptyState title="No HMOs yet" text={canEdit ? "Add the HMOs you bill." : "The cashier or the medical director adds them."} />
      ) : (
        <Card>
          <ul className="divide-y divide-rule-soft text-sm">
            {list.data.map((p) => (
              <li key={p.id} className="flex flex-wrap items-start gap-3 py-3">
                <div className="min-w-0 flex-1">
                  <p className="flex items-center gap-2 font-bold text-ink">
                    {p.name}
                    {!p.active && <Badge>Inactive</Badge>}
                  </p>
                  <p className="text-xs text-muted">{[p.contactName, p.phone, p.claimEmail].filter(Boolean).join(", ") || "No contact details"}</p>
                  {p.tariff && <p className="mt-1 whitespace-pre-line text-xs text-slate-700">{p.tariff}</p>}
                </div>
                {canEdit && editing === null && (
                  <Button variant="ghost" className="min-h-9 px-2.5" onClick={() => setEditing(p)}>
                    Edit
                  </Button>
                )}
              </li>
            ))}
          </ul>
        </Card>
      )}
    </div>
  );
}

function ProviderForm({ provider, onCancel, onSaved }: { provider: HmoProviderDto | null; onCancel: () => void; onSaved: () => void }) {
  const [name, setName] = useState(provider?.name ?? "");
  const [contactName, setContactName] = useState(provider?.contactName ?? "");
  const [phone, setPhone] = useState(provider?.phone ?? "");
  const [claimEmail, setClaimEmail] = useState(provider?.claimEmail ?? "");
  const [tariff, setTariff] = useState(provider?.tariff ?? "");
  const [active, setActive] = useState(provider?.active ?? true);
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const body = { name: name.trim(), contactName, phone, claimEmail, tariff, active };
    const res = await run(() =>
      provider ? api(`/api/care/hmo/providers/${provider.id}`, { method: "PUT", body }) : api("/api/care/hmo/providers", { method: "POST", body }),
    );
    if (res.ok) onSaved();
  }

  return (
    <Card className="space-y-3">
      <SectionTitle>{provider ? `Edit ${provider.name}` : "Add an HMO"}</SectionTitle>
      <form onSubmit={submit} className="space-y-3">
        <div className="grid gap-3 sm:grid-cols-2">
          <Input label="Name" required maxLength={120} value={name} onChange={(e) => setName(e.target.value)} error={error?.field("name")} />
          <Input label="Claims email" type="email" maxLength={200} value={claimEmail} onChange={(e) => setClaimEmail(e.target.value)} error={error?.field("claimEmail")} />
          <Input label="Contact person" maxLength={120} value={contactName} onChange={(e) => setContactName(e.target.value)} error={error?.field("contactName")} />
          <Input label="Phone" maxLength={30} value={phone} onChange={(e) => setPhone(e.target.value)} error={error?.field("phone")} />
        </div>
        <Textarea label="Tariff notes" rows={3} maxLength={2000} value={tariff} onChange={(e) => setTariff(e.target.value)} error={error?.field("tariff")} hint="What the HMO pays for, co-pays, limits." />
        {provider && <Checkbox checked={active} onChange={setActive} label="Active (offered for new cover and claims)" />}
        <ErrorBox error={error && !["name", "claimEmail", "contactName", "phone", "tariff"].some((f) => error.field(f)) ? error : null} />
        <div className="flex gap-2">
          <Button type="submit" loading={busy} disabled={!name.trim()}>
            Save
          </Button>
          <Button variant="ghost" onClick={onCancel}>
            Cancel
          </Button>
        </div>
      </form>
    </Card>
  );
}
