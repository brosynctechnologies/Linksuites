"use client";

import { useState, type FormEvent } from "react";
import { RequireArea } from "@/components/console";
import { EditIcon, PlusIcon } from "@/components/icons";
import { useToast } from "@/components/toast";
import { Button, Checkbox, EmptyState, ErrorPanel, FormErrors, Input, Loading, PageHeader, Panel, SidePanel, StatusBadge, TableScroll, Textarea } from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { day, num } from "@/lib/format";
import type { PartnerCategory, PartnerDto } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const CATEGORIES: { value: PartnerCategory; label: string }[] = [
  { value: "Mortgage", label: "Mortgage" },
  { value: "Movers", label: "Movers" },
  { value: "Interior", label: "Interior" },
];

export default function PartnersPage() {
  return (
    <RequireArea area="moderation">
      <Partners />
    </RequireArea>
  );
}

/** PropertyLink partners: who receives seekers' opted-in leads, by category. Switch a partner off to stop its leads. */
function Partners() {
  const { data, error, reload } = useApi<PartnerDto[]>("/api/admin/property/partners");
  const [editing, setEditing] = useState<PartnerDto | "new" | null>(null);

  return (
    <>
      <PageHeader
        title="Partners"
        subtitle="Approved PropertyLink partners. Seekers who tick a box for offers in a partner's categories are emailed to active partners, once a month at most per category."
        action={
          <Button onClick={() => setEditing("new")}>
            <PlusIcon className="h-4 w-4" /> Add partner
          </Button>
        }
      />
      <Panel flush>
        {error && <ErrorPanel error={error} onRetry={reload} className="m-3" />}
        {!data && !error && <Loading />}
        {data && data.length === 0 && <EmptyState title="No partners yet" text="Add a mortgage lender, mover or interior designer to start sending opted-in leads." />}
        {data && data.length > 0 && (
          <TableScroll label="Partners">
            <table className="data-table min-w-[720px]">
              <thead>
                <tr>
                  <th>Partner</th>
                  <th>Categories</th>
                  <th>Leads to</th>
                  <th className="text-right">Leads</th>
                  <th>Last lead</th>
                  <th>Status</th>
                  <th className="w-px">
                    <span className="sr-only">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {data.map((p) => (
                  <tr key={p.id}>
                    <td className="font-medium">{p.name}</td>
                    <td>{p.categories.join(", ")}</td>
                    <td>{p.contactEmail}</td>
                    <td className="text-right tabular-nums">{num(p.leadCount)}</td>
                    <td>{p.lastLeadAt ? day(p.lastLeadAt) : "None yet"}</td>
                    <td>{p.active ? <StatusBadge tone="ok">Active</StatusBadge> : <StatusBadge tone="neutral">Off</StatusBadge>}</td>
                    <td className="!py-1">
                      <button
                        type="button"
                        onClick={() => setEditing(p)}
                        className="inline-flex h-9 w-9 items-center justify-center rounded-control text-muted hover:bg-concrete"
                        aria-label={`Edit ${p.name}`}
                      >
                        <EditIcon className="h-4 w-4" />
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}
      </Panel>
      <SidePanel open={!!editing} onClose={() => setEditing(null)} title={editing && editing !== "new" ? `Edit ${editing.name}` : "Add a partner"}>
        {editing && (
          <PartnerForm
            key={editing === "new" ? "new" : editing.id}
            partner={editing === "new" ? null : editing}
            onSaved={() => {
              setEditing(null);
              reload();
            }}
          />
        )}
      </SidePanel>
    </>
  );
}

function PartnerForm({ partner, onSaved }: { partner: PartnerDto | null; onSaved: () => void }) {
  const toast = useToast();
  const [name, setName] = useState(partner?.name ?? "");
  const [categories, setCategories] = useState<PartnerCategory[]>(partner?.categories ?? []);
  const [contactEmail, setContactEmail] = useState(partner?.contactEmail ?? "");
  const [website, setWebsite] = useState(partner?.website ?? "");
  const [description, setDescription] = useState(partner?.description ?? "");
  const [active, setActive] = useState(partner?.active ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    const body = { name: name.trim(), categories, contactEmail: contactEmail.trim(), website: website.trim() || null, description: description.trim() || null, active };
    try {
      if (partner) await api(`/api/admin/property/partners/${partner.id}`, { method: "PUT", body });
      else await api("/api/admin/property/partners", { method: "POST", body });
      toast(partner ? "Partner saved" : "Partner added");
      onSaved();
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} className="space-y-4" noValidate>
      <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} error={error?.field("name")} required />
      <fieldset>
        <legend className="text-sm font-medium text-graphite">Categories</legend>
        {CATEGORIES.map((c) => (
          <Checkbox
            key={c.value}
            label={c.label}
            checked={categories.includes(c.value)}
            onChange={(on) => setCategories((xs) => (on ? [...xs, c.value] : xs.filter((x) => x !== c.value)))}
          />
        ))}
        {error?.field("categories") && <p className="text-sm text-stop">{error.field("categories")}</p>}
      </fieldset>
      <Input
        label="Leads email"
        type="email"
        value={contactEmail}
        onChange={(e) => setContactEmail(e.target.value)}
        error={error?.field("contactEmail")}
        hint="Every opted-in lead is emailed here."
        required
      />
      <Input label="Website (optional)" value={website} onChange={(e) => setWebsite(e.target.value)} error={error?.field("website")} placeholder="https://" />
      <Textarea label="Notes (optional)" rows={3} value={description} onChange={(e) => setDescription(e.target.value)} error={error?.field("description")} />
      <Checkbox label="Active" hint="Only active partners receive leads." checked={active} onChange={setActive} />
      <FormErrors error={error} fields={["name", "categories", "contactEmail", "website", "description"]} />
      <div className="flex justify-end">
        <Button type="submit" loading={busy} disabled={!name.trim() || categories.length === 0}>
          {partner ? "Save partner" : "Add partner"}
        </Button>
      </div>
    </form>
  );
}
