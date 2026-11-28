"use client";

import { useState, type FormEvent } from "react";
import { RequireArea } from "@/components/console";
import { ConfirmDialog } from "@/components/confirm";
import { useToast } from "@/components/toast";
import {
  Button,
  Checkbox,
  EmptyState,
  ErrorPanel,
  Facts,
  FormErrors,
  Input,
  Loading,
  PageHeader,
  Panel,
  SidePanel,
  StatusBadge,
  TableScroll,
  Textarea,
} from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { num, plural, stamp } from "@/lib/format";
import type { CampaignAudience, CampaignDto, SaveCampaignRequest } from "@/lib/growth-types";
import { PRODUCTS, productName } from "@/lib/products";
import { useApi } from "@/lib/use-api";

const SUBJECT_MAX = 150;
const BODY_MAX = 10_000;
const FIELDS = ["subject", "body", "products", "planCodes", "activeWithinDays", "allMembers", "audience", "scheduledFor"];

export default function CampaignsPage() {
  return (
    <RequireArea area="admins">
      <Campaigns />
    </RequireArea>
  );
}

function Campaigns() {
  const list = useApi<CampaignDto[]>("/api/platform/campaigns");
  const [open, setOpen] = useState<CampaignDto | "new" | null>(null);

  function replace(c: CampaignDto) {
    list.setData((rows) => {
      const all = rows ?? [];
      return all.some((r) => r.id === c.id) ? all.map((r) => (r.id === c.id ? c : r)) : [c, ...all];
    });
    setOpen(c);
  }

  return (
    <>
      <PageHeader
        title="Email campaigns"
        subtitle="Announcements to the people who run businesses on LinkSuite. Sending is spread over the day under the daily email cap; everyone can unsubscribe in one click, and that never stops their account or business emails."
        action={<Button onClick={() => setOpen("new")}>New campaign</Button>}
      />
      <Panel flush>
        {list.error && <ErrorPanel error={list.error} onRetry={list.reload} className="m-3" />}
        {!list.data && !list.error && <Loading />}
        {list.data && list.data.length === 0 && <EmptyState title="No campaigns yet" text="Write an announcement, choose who gets it, send yourself a test, then send or schedule it." />}
        {list.data && list.data.length > 0 && (
          <TableScroll label="Campaigns">
            <table className="data-table min-w-[900px]" aria-busy={list.loading || undefined}>
              <thead>
                <tr>
                  <th>Subject</th>
                  <th>Status</th>
                  <th>Audience</th>
                  <th className="num">Recipients</th>
                  <th className="num">Sent</th>
                  <th className="num">Failed</th>
                  <th className="num">Unsubscribed</th>
                  <th>When</th>
                </tr>
              </thead>
              <tbody>
                {list.data.map((c) => (
                  <tr key={c.id}>
                    <td className="max-w-72">
                      <button type="button" className="text-left font-medium underline decoration-line underline-offset-2 hover:decoration-graphite" onClick={() => setOpen(c)}>
                        {c.subject}
                      </button>
                    </td>
                    <td>
                      <StatusBadge status={c.status} />
                    </td>
                    <td className="max-w-72 text-sm">{audienceText(c)}</td>
                    <td className="num">{num(c.stats.recipients)}</td>
                    <td className="num">{num(c.stats.sent)}</td>
                    <td className="num">{num(c.stats.failed)}</td>
                    <td className="num">{num(c.stats.unsubscribed)}</td>
                    <td className="tnum text-sm">{whenText(c)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}
      </Panel>

      <SidePanel open={!!open} onClose={() => setOpen(null)} title={open === "new" ? "New campaign" : open ? open.subject : "Campaign"}>
        {open && <CampaignPanel key={open === "new" ? "new" : open.id} campaign={open === "new" ? null : open} onChanged={replace} />}
      </SidePanel>
    </>
  );
}

function audienceText(a: CampaignAudience) {
  const who = a.allMembers ? "Everyone on the team" : "Owners";
  const products = a.products.length ? a.products.map(productName).join(", ") : "all products";
  const plans = a.planCodes.length ? `, plans ${a.planCodes.join(", ")}` : "";
  const active = a.activeWithinDays ? `, signed in within ${plural(a.activeWithinDays, "day")}` : "";
  return `${who} of ${products}${plans}${active}`;
}

function whenText(c: CampaignDto) {
  if (c.status === "Scheduled" && c.scheduledFor) return `Starts ${stamp(c.scheduledFor)}`;
  if (c.completedAt) return `${c.status === "Cancelled" ? "Cancelled" : "Finished"} ${stamp(c.completedAt)}`;
  if (c.startedAt) return `Started ${stamp(c.startedAt)}`;
  return `Drafted ${stamp(c.createdAt)}`;
}

function CampaignPanel({ campaign, onChanged }: { campaign: CampaignDto | null; onChanged: (c: CampaignDto) => void }) {
  const editable = !campaign || campaign.status === "Draft" || campaign.status === "Scheduled";
  return (
    <div className="space-y-6">
      {campaign && <Stats campaign={campaign} />}
      {editable ? <Editor campaign={campaign} onSaved={onChanged} /> : <ReadOnly campaign={campaign!} />}
      {campaign && <Actions campaign={campaign} onChanged={onChanged} />}
    </div>
  );
}

function Stats({ campaign: c }: { campaign: CampaignDto }) {
  return (
    <Facts
      items={[
        { label: "Status", value: <StatusBadge status={c.status} /> },
        { label: "When", value: whenText(c) },
        { label: "Recipients", value: num(c.stats.recipients) },
        { label: "Waiting (daily cap)", value: num(c.stats.waiting) },
        { label: "Queued", value: num(c.stats.queued) },
        { label: "Sent", value: num(c.stats.sent) },
        { label: "Failed", value: num(c.stats.failed) },
        { label: "Skipped (opted out or suspended)", value: num(c.stats.skipped) },
        { label: "Unsubscribed from this email", value: num(c.stats.unsubscribed) },
        { label: "Created by", value: c.createdByName ?? "—" },
      ]}
    />
  );
}

function ReadOnly({ campaign: c }: { campaign: CampaignDto }) {
  return (
    <div className="space-y-2">
      <p className="text-sm text-muted">{audienceText(c)}</p>
      <h3 className="font-semibold">{c.subject}</h3>
      <pre className="rounded-control border border-line bg-concrete-2 p-3 text-sm whitespace-pre-wrap">{c.body}</pre>
    </div>
  );
}

function Editor({ campaign, onSaved }: { campaign: CampaignDto | null; onSaved: (c: CampaignDto) => void }) {
  const toast = useToast();
  const [form, setForm] = useState<SaveCampaignRequest>(
    campaign
      ? { subject: campaign.subject, body: campaign.body, products: campaign.products, planCodes: campaign.planCodes, activeWithinDays: campaign.activeWithinDays, allMembers: campaign.allMembers }
      : { subject: "", body: "", products: [], planCodes: [], activeWithinDays: null, allMembers: false },
  );
  const [plans, setPlans] = useState(form.planCodes.join(", "));
  const [days, setDays] = useState(form.activeWithinDays ? String(form.activeWithinDays) : "");
  const [count, setCount] = useState<number | null>(null);
  const [counting, setCounting] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  function body(): SaveCampaignRequest {
    return {
      ...form,
      planCodes: plans.split(/[\s,]+/).map((p) => p.trim().toLowerCase()).filter(Boolean),
      activeWithinDays: days.trim() ? Number(days) : null,
    };
  }

  function toggleProduct(key: string, on: boolean) {
    setForm((f) => ({ ...f, products: on ? [...f.products, key] : f.products.filter((p) => p !== key) }));
    setCount(null);
  }

  async function countAudience() {
    setCounting(true);
    setError(null);
    try {
      const b = body();
      const r = await api<{ count: number }>("/api/platform/campaigns/audience", { body: { products: b.products, planCodes: b.planCodes, activeWithinDays: b.activeWithinDays, allMembers: b.allMembers } });
      setCount(r.count);
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setCounting(false);
    }
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      const saved = campaign
        ? await api<CampaignDto>(`/api/platform/campaigns/${campaign.id}`, { method: "PUT", body: body() })
        : await api<CampaignDto>("/api/platform/campaigns", { body: body() });
      toast(campaign ? "Campaign saved" : "Campaign created");
      onSaved(saved);
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setSaving(false);
    }
  }

  return (
    <form onSubmit={save} className="space-y-4">
      <FormErrors error={error} fields={FIELDS} />
      <Input label="Subject" value={form.subject} maxLength={SUBJECT_MAX} onChange={(e) => setForm({ ...form, subject: e.target.value })} error={error?.field("subject")} required />
      <Textarea
        label="Message"
        rows={10}
        value={form.body}
        counter={{ max: BODY_MAX }}
        onChange={(e) => setForm({ ...form, body: e.target.value })}
        error={error?.field("body")}
        hint="Plain text. Simple markdown works: # Heading, ## Smaller heading, **bold**, _italics_, [link text](https://…) and - bullet lines. It goes out in the branded email layout with an unsubscribe link at the bottom."
        required
      />
      <fieldset className="space-y-1">
        <legend className="text-sm font-medium">Products</legend>
        <p className="text-xs text-muted">None ticked means every product.</p>
        <div className="grid grid-cols-2 gap-x-4">
          {PRODUCTS.map((p) => (
            <Checkbox key={p.key} label={p.name} checked={form.products.includes(p.key)} onChange={(on) => toggleProduct(p.key, on)} />
          ))}
        </div>
        {error?.field("products") && <p className="text-xs font-medium text-stop">{error.field("products")}</p>}
      </fieldset>
      <Input
        label="Plans"
        value={plans}
        onChange={(e) => {
          setPlans(e.target.value);
          setCount(null);
        }}
        hint="Plan codes, separated by commas (for example free, pro). Empty means any plan."
        error={error?.field("planCodes")}
      />
      <Input
        label="Signed in within (days)"
        type="number"
        min={1}
        max={365}
        value={days}
        onChange={(e) => {
          setDays(e.target.value);
          setCount(null);
        }}
        hint="Empty means anyone, however long ago they last signed in."
        error={error?.field("activeWithinDays")}
      />
      <Checkbox
        label="Everyone on the team, not only owners"
        hint="All active team members of the chosen products' businesses."
        checked={form.allMembers}
        onChange={(v) => {
          setForm({ ...form, allMembers: v });
          setCount(null);
        }}
      />
      {error?.field("allMembers") && <p className="text-xs font-medium text-stop">{error.field("allMembers")}</p>}
      <p className="text-xs text-muted">Suspended or closed businesses and people who unsubscribed are always left out.</p>
      <div className="flex flex-wrap items-center gap-3">
        <Button variant="secondary" onClick={countAudience} loading={counting}>
          Count recipients
        </Button>
        {count !== null && (
          <span className="text-sm" aria-live="polite">
            {plural(count, "person", "people")} would get it now.
          </span>
        )}
      </div>
      <div className="flex justify-end">
        <Button type="submit" loading={saving}>
          {campaign ? "Save changes" : "Create campaign"}
        </Button>
      </div>
    </form>
  );
}

function Actions({ campaign: c, onChanged }: { campaign: CampaignDto; onChanged: (c: CampaignDto) => void }) {
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [confirm, setConfirm] = useState<"send" | "schedule" | "cancel" | null>(null);
  const [at, setAt] = useState("");
  const canSend = c.status === "Draft" || c.status === "Scheduled";
  const canCancel = c.status === "Scheduled" || c.status === "Sending" || c.status === "Draft";

  async function test() {
    setBusy(true);
    setError(null);
    try {
      await api(`/api/platform/campaigns/${c.id}/test`, { method: "POST" });
      toast("Test sent to your email");
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setBusy(false);
    }
  }

  async function act(path: string, body: unknown, done: string) {
    const updated = await api<CampaignDto>(`/api/platform/campaigns/${c.id}/${path}`, { method: "POST", body });
    setConfirm(null);
    toast(done);
    onChanged(updated);
  }

  return (
    <section className="space-y-3 border-t border-line pt-4">
      <h3 className="text-sm font-semibold">Send</h3>
      <ErrorPanel error={error} />
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" onClick={test} loading={busy}>
          Send me a test
        </Button>
        {canSend && <Button onClick={() => setConfirm("send")}>Send now</Button>}
        {canCancel && (
          <Button variant="danger" onClick={() => setConfirm("cancel")}>
            Cancel campaign
          </Button>
        )}
      </div>
      {canSend && (
        <div className="flex flex-wrap items-end gap-2">
          <Input label="Or schedule for" type="datetime-local" value={at} onChange={(e) => setAt(e.target.value)} />
          <Button variant="secondary" disabled={!at} onClick={() => setConfirm("schedule")}>
            Schedule
          </Button>
        </div>
      )}

      <ConfirmDialog
        open={confirm === "send"}
        onClose={() => setConfirm(null)}
        title="Send this campaign now?"
        effect="The recipients are fixed now and the emails go out over the coming hours under the daily cap. It can be cancelled while some are still waiting."
        confirmLabel="Send now"
        onConfirm={() => act("send", {}, "Campaign sending")}
        fields={FIELDS}
      />
      <ConfirmDialog
        open={confirm === "schedule"}
        onClose={() => setConfirm(null)}
        title="Schedule this campaign?"
        effect={at ? `Sending starts ${stamp(new Date(at).toISOString())}. The recipients are fixed then.` : ""}
        confirmLabel="Schedule"
        onConfirm={() => act("send", { scheduledFor: new Date(at).toISOString() }, "Campaign scheduled")}
        fields={FIELDS}
      />
      <ConfirmDialog
        open={confirm === "cancel"}
        onClose={() => setConfirm(null)}
        title="Cancel this campaign?"
        effect="Emails already queued still go; everyone still waiting is dropped. This can't be undone."
        confirmLabel="Cancel campaign"
        danger
        onConfirm={() => act("cancel", {}, "Campaign cancelled")}
      />
    </section>
  );
}
