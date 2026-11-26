"use client";

import Link from "next/link";
import { useState, type FormEvent, type ReactNode } from "react";
import { RequireArea } from "@/components/console";
import { reasonProblem, REASON_MAX, REASON_MIN } from "@/components/confirm";
import { FilterBar, SearchFilter } from "@/components/filters";
import { useToast } from "@/components/toast";
import {
  Button,
  EmptyState,
  ErrorPanel,
  FormErrors,
  Input,
  Loading,
  PageHeader,
  Pager,
  Panel,
  ProductChip,
  Select,
  SidePanel,
  StatusBadge,
  TableScroll,
  Textarea,
  cx,
} from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { day, money, num, stamp } from "@/lib/format";
import type { Paged, SmsAdjustRequest, SmsBusinessRow, SmsLedgerRow, SmsOverviewDto, SmsTotals } from "@/lib/types";
import { qs, useApi } from "@/lib/use-api";
import { useUrlFilters } from "@/lib/use-filters";

const KEYS = ["q"] as const;
const KIND_LABEL: Record<string, string> = { TopUp: "Top-up", Send: "Send", Refund: "Refund", Adjustment: "Adjustment" };

export default function SmsPage() {
  return (
    <RequireArea area="money">
      <Sms />
    </RequireArea>
  );
}

function Sms() {
  const overview = useApi<SmsOverviewDto>("/api/platform/sms");
  const f = useUrlFilters(KEYS);
  const { q } = f.values;
  const list = useApi<Paged<SmsBusinessRow>>(`/api/platform/sms/businesses${qs({ q, page: f.page })}`);
  const [open, setOpen] = useState<SmsBusinessRow | null>(null);

  return (
    <>
      <PageHeader
        title="SMS"
        subtitle="Text messages businesses send to their customers, paid from SMS credit they top up. Sign-in codes are paid by the platform and never come out of a business's credit."
      />

      {overview.error && <ErrorPanel error={overview.error} onRetry={overview.reload} className="mb-4" />}
      {!overview.data && !overview.error && <Loading />}
      {overview.data && <Overview data={overview.data} />}

      <h2 className="mt-6 mb-2 text-base font-semibold text-graphite">Businesses</h2>
      <FilterBar onClear={f.clear} active={f.active}>
        <SearchFilter label="Search" placeholder="Business name" value={q} onCommit={(v) => f.set({ q: v })} />
      </FilterBar>
      <Panel flush>
        {list.error && <ErrorPanel error={list.error} onRetry={list.reload} className="m-3" />}
        {!list.data && !list.error && <Loading />}
        {list.data && list.data.items.length === 0 && (
          <EmptyState title={q ? "No businesses match this search" : "No businesses have SMS credit yet"} text="Businesses show here once they top up SMS credit or switch on a message type." />
        )}
        {list.data && list.data.items.length > 0 && (
          <>
            <TableScroll label="Businesses using SMS">
              <table className="data-table min-w-[900px]" aria-busy={list.loading || undefined}>
                <thead>
                  <tr>
                    <th>Business</th>
                    <th>Product</th>
                    <th>Messages switched on</th>
                    <th className="num">Sent, 30 days</th>
                    <th>Last top-up</th>
                    <th className="num">Credit</th>
                    <th>
                      <span className="sr-only">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {list.data.items.map((b) => (
                    <tr key={b.tenantId}>
                      <td className="max-w-56">
                        <Link href={`/businesses/${b.tenantId}`} className="underline decoration-line underline-offset-2 hover:decoration-graphite">
                          {b.name || "(unnamed)"}
                        </Link>
                      </td>
                      <td>
                        <ProductChip product={b.product} />
                      </td>
                      <td className="max-w-72 text-sm">{b.enabledTypes.length ? b.enabledTypes.map(typeLabel).join(", ") : <span className="text-muted">None</span>}</td>
                      <td className="num">{num(b.sentLast30Days)}</td>
                      <td className="tnum">{b.lastTopUpAt ? day(b.lastTopUpAt) : <span className="text-muted">Never</span>}</td>
                      <td className={cx("num font-medium", b.balanceMinor <= 0 && "text-muted")}>{money(b.balanceMinor)}</td>
                      <td className="text-right">
                        <Button variant="secondary" onClick={() => setOpen(b)}>
                          Credit
                        </Button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
            <Pager page={list.data.page} pageSize={list.data.pageSize} total={list.data.total} onPage={(p) => f.set({ page: p })} />
          </>
        )}
      </Panel>

      <SidePanel open={!!open} onClose={() => setOpen(null)} title={open ? `SMS credit: ${open.name || "(unnamed)"}` : "SMS credit"}>
        {open && (
          <CreditPanel
            key={open.tenantId}
            business={open}
            onAdjusted={(row) => {
              setOpen((b) => (b ? { ...b, balanceMinor: row.balanceAfterMinor } : b));
              list.reload();
              overview.reload();
            }}
          />
        )}
      </SidePanel>
    </>
  );
}

/** "AppointmentReminder" → "Appointment reminder". */
function typeLabel(t: string) {
  const words = t.replace(/([a-z0-9])([A-Z])/g, "$1 $2").toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

// ---------- Overview ----------

function Overview({ data }: { data: SmsOverviewDto }) {
  const balance = data.providerBalance;
  return (
    <>
      <div className="grid gap-4 sm:grid-cols-2 xl:grid-cols-5">
        <Card label="Provider">
          <p className="flex flex-wrap items-center gap-2 text-lg font-semibold">
            {data.provider === "Log" ? "Log only" : data.provider}
            <StatusBadge tone={data.enabled ? "ok" : "stop"}>{data.enabled ? "On" : "Off"}</StatusBadge>
          </p>
          <p className="text-xs text-muted">
            Sender ID {data.senderId ? <span className="font-mono text-graphite">{data.senderId}</span> : "not set"}
            {data.channel ? ` · ${data.channel} channel` : ""}
          </p>
          {data.provider === "Log" && <p className="mt-1 text-xs text-wait">Messages are written to the server log, not sent.</p>}
        </Card>
        <Card label="Provider wallet">
          {balance ? (
            <p className="tnum text-lg font-semibold">{money(Math.round(balance.amount * 100), balance.currency)}</p>
          ) : (
            <p className="text-sm font-medium text-stop">{data.providerBalanceError || "Not available"}</p>
          )}
          <p className="text-xs text-muted">What the platform has left to send with</p>
        </Card>
        <Card label="Credit held by businesses">
          <p className="tnum text-lg font-semibold">{money(data.creditHeldMinor)}</p>
          <p className="text-xs text-muted">Unspent credit across every business</p>
        </Card>
        <Card label="Top-ups, last 30 days">
          <p className="tnum text-lg font-semibold">{money(data.topUpsLast30DaysMinor)}</p>
        </Card>
        <Card label="Price per page">
          <p className="tnum text-lg font-semibold">{money(data.priceMinor)}</p>
          <p className="text-xs text-muted">Charged to the business per SMS page</p>
        </Card>
      </div>

      <Panel title="Messages" flush className="mt-4">
        <TableScroll label="SMS totals">
          <table className="data-table min-w-[480px]">
            <thead>
              <tr>
                <th />
                <th className="num">Last 30 days</th>
                <th className="num">All time</th>
              </tr>
            </thead>
            <tbody>
              {TOTAL_ROWS.map((r) => (
                <tr key={r.key}>
                  <td>{r.label}</td>
                  <td className="num">{r.money ? money(data.last30Days[r.key]) : num(data.last30Days[r.key])}</td>
                  <td className="num">{r.money ? money(data.allTime[r.key]) : num(data.allTime[r.key])}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </TableScroll>
        <p className="border-t border-line px-4 py-2.5 text-xs text-muted">
          Sign-in codes are platform-paid: they are counted here but never charged to a business. Failed, refused and expired messages are refunded to the business.
        </p>
      </Panel>
    </>
  );
}

const TOTAL_ROWS: { key: keyof SmsTotals; label: string; money?: boolean }[] = [
  { key: "sent", label: "Sent" },
  { key: "queued", label: "Queued" },
  { key: "failed", label: "Failed" },
  { key: "refused", label: "Refused by the provider" },
  { key: "expired", label: "Expired" },
  { key: "pages", label: "Pages" },
  { key: "signInCodes", label: "Sign-in codes (platform-paid)" },
  { key: "chargedMinor", label: "Charged to businesses", money: true },
];

function Card({ label, children }: { label: string; children: ReactNode }) {
  return (
    <section className="min-w-0 rounded-panel border border-line bg-surface px-4 py-3">
      <h2 className="text-sm text-muted">{label}</h2>
      <div className="mt-0.5">{children}</div>
    </section>
  );
}

// ---------- Credit panel: ledger and manual adjustment ----------

function CreditPanel({ business, onAdjusted }: { business: SmsBusinessRow; onAdjusted: (row: SmsLedgerRow) => void }) {
  const ledger = useApi<SmsLedgerRow[]>(`/api/platform/sms/businesses/${business.tenantId}/ledger`);

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <div>
          <p className="text-sm text-muted">Credit</p>
          <p className="tnum text-2xl font-semibold">{money(business.balanceMinor)}</p>
        </div>
        <ProductChip product={business.product} />
      </div>

      <AdjustForm
        business={business}
        onAdjusted={(row) => {
          ledger.setData((rows) => [row, ...(rows ?? [])]);
          onAdjusted(row);
        }}
      />

      <section>
        <h3 className="mb-2 text-sm font-semibold text-graphite">Ledger</h3>
        {ledger.error && <ErrorPanel error={ledger.error} onRetry={ledger.reload} />}
        {!ledger.data && !ledger.error && <Loading />}
        {ledger.data && ledger.data.length === 0 && <p className="text-sm text-muted">No credit movements yet.</p>}
        {ledger.data && ledger.data.length > 0 && (
          <div className="rounded-panel border border-line">
            <TableScroll label="SMS credit ledger">
              <table className="data-table min-w-[480px]">
                <thead>
                  <tr>
                    <th>When</th>
                    <th>Kind</th>
                    <th className="num">Amount</th>
                    <th className="num">Balance</th>
                  </tr>
                </thead>
                <tbody>
                  {ledger.data.map((r) => (
                    <tr key={r.id}>
                      <td className="tnum">
                        {stamp(r.createdAt)}
                        {r.note && <span className="block max-w-64 text-xs break-words whitespace-normal text-muted">{r.note}</span>}
                      </td>
                      <td>{KIND_LABEL[r.kind] ?? r.kind}</td>
                      <td className={cx("num font-medium", r.amountMinor > 0 ? "text-ok" : "text-graphite")}>
                        {r.amountMinor > 0 ? "+" : ""}
                        {money(r.amountMinor)}
                      </td>
                      <td className="num">{money(r.balanceAfterMinor)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
          </div>
        )}
      </section>
    </div>
  );
}

/** "1,500.50" → 150050 kobo; null when it isn't a positive amount with at most two decimals. */
function parseNaira(text: string): number | null {
  const t = text.replace(/,/g, "").trim();
  if (!/^\d+(\.\d{1,2})?$/.test(t)) return null;
  const minor = Math.round(Number(t) * 100);
  return minor > 0 ? minor : null;
}

function AdjustForm({ business, onAdjusted }: { business: SmsBusinessRow; onAdjusted: (row: SmsLedgerRow) => void }) {
  const toast = useToast();
  const [direction, setDirection] = useState<"add" | "remove">("add");
  const [amount, setAmount] = useState("");
  const [reason, setReason] = useState("");
  const [touched, setTouched] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  const minor = parseNaira(amount);
  const amountProblem = minor === null ? "Enter an amount in naira, like 5000 or 2500.50." : direction === "remove" && minor > business.balanceMinor ? `The business has only ${money(business.balanceMinor)} of credit.` : null;
  const reasonLocal = reasonProblem(reason);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setTouched(true);
    if (amountProblem || reasonLocal || minor === null) return;
    setBusy(true);
    setError(null);
    const body: SmsAdjustRequest = { amountMinor: direction === "add" ? minor : -minor, reason: reason.trim() };
    try {
      const row = await api<SmsLedgerRow>(`/api/platform/sms/businesses/${business.tenantId}/adjust`, { method: "POST", body });
      toast(direction === "add" ? "Credit added" : "Credit removed");
      setAmount("");
      setReason("");
      setTouched(false);
      onAdjusted(row);
    } catch (err) {
      const apiErr = toApiError(err);
      if (apiErr.code === "sms_credit_negative" && !apiErr.detail) apiErr.detail = "This would take the business's credit below zero.";
      setError(apiErr);
    } finally {
      setBusy(false);
    }
  }

  const amountError = (touched ? amountProblem : null) ?? error?.field("amountMinor");
  const reasonError = (touched ? reasonLocal : null) ?? error?.field("reason");

  return (
    <form onSubmit={submit} noValidate className="space-y-3 rounded-panel border border-line bg-concrete-2 p-3">
      <h3 className="text-sm font-semibold text-graphite">Manual adjustment</h3>
      <div className="grid gap-3 sm:grid-cols-[10rem_1fr]">
        <Select label="Change" value={direction} onChange={(e) => setDirection(e.target.value as "add" | "remove")}>
          <option value="add">Add credit</option>
          <option value="remove">Remove credit</option>
        </Select>
        <Input
          label="Amount (₦)"
          inputMode="decimal"
          value={amount}
          onChange={(e) => setAmount(e.target.value)}
          onBlur={() => amount && setTouched(true)}
          placeholder="5000"
          error={amountError ?? undefined}
          className="tnum"
        />
      </div>
      <Textarea
        label="Reason"
        value={reason}
        onChange={(e) => setReason(e.target.value)}
        counter={{ min: REASON_MIN, max: REASON_MAX }}
        maxLength={REASON_MAX + 50}
        hint="Saved in the audit log with your name."
        error={reasonError ?? undefined}
        rows={2}
        required
      />
      <FormErrors error={error} fields={["amountMinor", "reason"]} />
      <div className="flex justify-end">
        <Button type="submit" variant={direction === "remove" ? "danger" : "primary"} loading={busy}>
          {direction === "add" ? "Add" : "Remove"} {minor !== null ? money(minor) : "credit"}
        </Button>
      </div>
    </form>
  );
}
