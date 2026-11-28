"use client";

import { useState, type FormEvent } from "react";
import { ConfirmDialog } from "@/components/confirm";
import { RequireArea, useAdmin } from "@/components/console";
import { useToast } from "@/components/toast";
import { Button, Dialog, EmptyState, ErrorPanel, FormErrors, Input, Loading, Mono, PageHeader, Panel, ProductChip, Select, StatusBadge, TableScroll, Textarea } from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { stamp } from "@/lib/format";
import { can } from "@/lib/roles";
import type { BusinessRow, FeatureFlagDto, FlagState, Paged, SaveFeatureFlagRequest } from "@/lib/types";
import { qs, useApi } from "@/lib/use-api";

const STATE_LABEL: Record<FlagState, string> = { Off: "Off", All: "On for everyone", Percentage: "Percentage", Named: "Named businesses" };
const FIELDS = ["key", "description", "state", "percentage", "businessIds"];

export default function FlagsPage() {
  return (
    <RequireArea area="flags">
      <Flags />
    </RequireArea>
  );
}

/** Who a flag is on for, in a few words. */
function reach(f: FeatureFlagDto): string {
  if (f.state === "Percentage") return `${f.percentage}% of businesses`;
  if (f.state === "Named") return `${f.businesses.length} named ${f.businesses.length === 1 ? "business" : "businesses"}`;
  return STATE_LABEL[f.state];
}

function Flags() {
  const { user } = useAdmin();
  const canEdit = can(user.platformRole, "flags.edit");
  const toast = useToast();
  const { data, error, reload } = useApi<FeatureFlagDto[]>("/api/platform/flags");
  const [editing, setEditing] = useState<FeatureFlagDto | "new" | null>(null);
  const [deleting, setDeleting] = useState<FeatureFlagDto | null>(null);
  const list = data ?? [];

  return (
    <>
      <PageHeader
        title="Feature flags"
        subtitle="Turn a feature on without a deploy: for everyone, a percentage of businesses (the same businesses each time) or named businesses. The apps pick up a change within a minute. Every change is in the audit log."
        action={canEdit && <Button onClick={() => setEditing("new")}>New flag</Button>}
      />
      <Panel flush>
        {error && <ErrorPanel error={error} onRetry={reload} className="m-3" />}
        {!data && !error && <Loading />}
        {data && list.length === 0 && <EmptyState title="No flags yet" text="A flag does nothing until a feature in the code checks it." />}
        {data && list.length > 0 && (
          <TableScroll label="Feature flags">
            <table className="data-table min-w-[900px]">
              <thead>
                <tr>
                  <th>Flag</th>
                  <th>On for</th>
                  <th>Changed</th>
                  {canEdit && (
                    <th>
                      <span className="sr-only">Actions</span>
                    </th>
                  )}
                </tr>
              </thead>
              <tbody>
                {list.map((f) => (
                  <tr key={f.key} className="align-top">
                    <td className="max-w-[28rem]">
                      <Mono>{f.key}</Mono>
                      <span className="block text-sm text-muted">{f.description}</span>
                    </td>
                    <td>
                      <StatusBadge tone={f.state === "Off" ? undefined : "ok"}>{reach(f)}</StatusBadge>
                      {f.state === "Named" && (
                        <span className="block text-xs text-muted">{f.businesses.map((b) => b.name || b.id).join(", ")}</span>
                      )}
                    </td>
                    <td className="tnum">
                      {stamp(f.updatedAt)}
                      {f.updatedByName && <span className="block text-xs text-muted">{f.updatedByName}</span>}
                    </td>
                    {canEdit && (
                      <td className="whitespace-nowrap">
                        <div className="flex gap-2">
                          <Button variant="secondary" onClick={() => setEditing(f)}>
                            Edit
                          </Button>
                          <Button variant="secondary" onClick={() => setDeleting(f)}>
                            Delete
                          </Button>
                        </div>
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}
      </Panel>

      {editing && (
        <FlagDialog
          flag={editing === "new" ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={() => {
            toast(editing === "new" ? "Flag added" : "Flag saved");
            setEditing(null);
            reload();
          }}
        />
      )}

      <ConfirmDialog
        open={!!deleting}
        onClose={() => setDeleting(null)}
        title="Delete flag"
        customer={false}
        effect={
          deleting && (
            <>
              Deletes <Mono>{deleting.key}</Mono>. Code that still checks it reads it as off, for every business.
            </>
          )
        }
        confirmLabel="Delete flag"
        danger
        onConfirm={async () => {
          if (!deleting) return;
          await api(`/api/platform/flags/${encodeURIComponent(deleting.key)}`, { method: "DELETE" });
          setDeleting(null);
          toast("Flag deleted");
          reload();
        }}
      />
    </>
  );
}

function FlagDialog({ flag, onClose, onSaved }: { flag: FeatureFlagDto | null; onClose: () => void; onSaved: () => void }) {
  const [key, setKey] = useState(flag?.key ?? "");
  const [description, setDescription] = useState(flag?.description ?? "");
  const [state, setState] = useState<FlagState>(flag?.state ?? "Off");
  const [percentage, setPercentage] = useState(String(flag?.percentage ?? 10));
  const [businesses, setBusinesses] = useState(flag?.businesses ?? []);
  const [search, setSearch] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const query = search.trim();
  const found = useApi<Paged<BusinessRow>>(state === "Named" && query.length >= 2 ? `/api/platform/businesses${qs({ q: query, pageSize: 8 })}` : null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    const body: SaveFeatureFlagRequest = {
      description: description.trim(),
      state,
      percentage: state === "Percentage" ? Number(percentage) : undefined,
      businessIds: state === "Named" ? businesses.map((b) => b.id) : undefined,
    };
    try {
      if (flag) await api(`/api/platform/flags/${encodeURIComponent(flag.key)}`, { method: "PUT", body });
      else await api("/api/platform/flags", { method: "POST", body: { ...body, key: key.trim() } });
      onSaved();
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Dialog open onClose={onClose} title={flag ? `Edit ${flag.key}` : "New feature flag"} customer={false}>
      <form onSubmit={submit} className="space-y-4" noValidate>
        {!flag && (
          <Input
            label="Key"
            value={key}
            onChange={(e) => setKey(e.target.value)}
            className="font-mono"
            hint="Lowercase letters, digits, dots and dashes, e.g. orders.new-checkout. The code checks this key; it can't change later."
            error={error?.field("key")}
          />
        )}
        <Textarea
          label="What it turns on"
          value={description}
          onChange={(e) => setDescription(e.target.value)}
          rows={2}
          maxLength={300}
          error={error?.field("description")}
        />
        <Select label="On for" value={state} onChange={(e) => setState(e.target.value as FlagState)} error={error?.field("state")}>
          {(Object.keys(STATE_LABEL) as FlagState[]).map((s) => (
            <option key={s} value={s}>
              {STATE_LABEL[s]}
            </option>
          ))}
        </Select>
        {state === "Percentage" && (
          <Input
            label="Percentage of businesses"
            type="number"
            min={0}
            max={100}
            value={percentage}
            onChange={(e) => setPercentage(e.target.value)}
            className="tnum"
            hint="The same businesses stay in as you raise it."
            error={error?.field("percentage")}
          />
        )}
        {state === "Named" && (
          <div className="space-y-2">
            <Input label="Add a business" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search by name" error={error?.field("businessIds")} />
            {query.length >= 2 && found.data && (
              <ul className="divide-y divide-line rounded-control border border-line">
                {found.data.items.length === 0 && <li className="px-3 py-2 text-sm text-muted">No business matches.</li>}
                {found.data.items.map((b) => (
                  <li key={b.id} className="flex items-center justify-between gap-2 px-3 py-2 text-sm">
                    <span>
                      {b.name} <ProductChip product={b.product} />
                    </span>
                    <Button
                      variant="secondary"
                      disabled={businesses.some((x) => x.id === b.id)}
                      onClick={() => setBusinesses((list) => [...list, { id: b.id, name: b.name, product: b.product }])}
                    >
                      Add
                    </Button>
                  </li>
                ))}
              </ul>
            )}
            {businesses.length > 0 && (
              <ul className="space-y-1">
                {businesses.map((b) => (
                  <li key={b.id} className="flex items-center justify-between gap-2 text-sm">
                    <span>
                      {b.name || <Mono>{b.id}</Mono>} {b.product && <ProductChip product={b.product} />}
                    </span>
                    <Button variant="secondary" onClick={() => setBusinesses((list) => list.filter((x) => x.id !== b.id))}>
                      Remove
                    </Button>
                  </li>
                ))}
              </ul>
            )}
          </div>
        )}
        <FormErrors error={error} fields={FIELDS} />
        <div className="flex flex-wrap justify-end gap-2 pt-1">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy}>
            {flag ? "Save flag" : "Add flag"}
          </Button>
        </div>
      </form>
    </Dialog>
  );
}
