"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import { api, ApiError, toApiError } from "@/lib/api";
import { useAuth } from "@/lib/auth";
import { formatMoney, toMinor } from "@/lib/money";
import { useApi } from "@/lib/use-api";
import { ApiErrorView, Badge, Button, ErrorBox, Input, Notice, PageHeader, PageLoader, Panel, Toggle, cx, formatDate, listClass } from "@/components/ui";
import type { Tone } from "@/components/badges";

// ---------- API shapes (GET /api/sms and friends) ----------

type SmsType = "AppointmentReminder" | "AbsenceAlert" | "OrderUpdate";
type SmsStatus = "Queued" | "Sending" | "Sent" | "Failed" | "Refused" | "Expired";

interface SmsMessage {
  id: string;
  type: SmsType;
  to: string;
  text: string;
  pages: number;
  costMinor: number;
  chargedMinor: number;
  status: SmsStatus;
  error: string | null;
  createdAt: string;
  sentAt: string | null;
}

interface SmsLedgerEntry {
  id: string;
  kind: "TopUp" | "Send" | "Refund" | "Adjustment";
  amountMinor: number;
  balanceAfterMinor: number;
  note: string | null;
  createdAt: string;
}

interface SmsOverview {
  enabled: boolean;
  balanceMinor: number;
  currency: string;
  priceMinor: number;
  textsLeft: number;
  lowBalance: boolean;
  minTopUpMinor: number;
  maxTopUpMinor: number;
  types: { type: SmsType; label: string; enabled: boolean }[];
  recent: SmsMessage[];
  ledger: SmsLedgerEntry[];
}

interface SmsMessagePage {
  items: SmsMessage[];
  page: number;
  pageSize: number;
  total: number;
}

type PurchaseState = "Checking" | "Paid" | "Pending" | "Unavailable" | null;

/** ₦1,000, ₦5,000 and ₦20,000, in kobo. */
const PRESETS = [100_000, 500_000, 2_000_000];

const STATUS_TONE: Record<SmsStatus, Tone> = {
  Queued: "outline",
  Sending: "marigold",
  Sent: "leaf",
  Failed: "hibiscus",
  Refused: "hibiscus",
  Expired: "neutral",
};

const LEDGER_LABEL: Record<SmsLedgerEntry["kind"], string> = {
  TopUp: "Credit bought",
  Send: "Text sent",
  Refund: "Refund",
  Adjustment: "Adjustment",
};

// ---------- Back from the payment page with ?reference= ----------

const RECHECK_EVERY_MS = 3_000;
const RECHECK_FOR_MS = 30_000;

/** One verify request per reference at a time (a second mount in development shares the first). */
const inFlight = new Map<string, Promise<PurchaseState>>();

function verifyPurchase(reference: string): Promise<PurchaseState> {
  const running = inFlight.get(reference);
  if (running) return running;
  const request = api<{ status: "Pending" | "Paid" }>("/api/sms/purchases/verify", { method: "POST", body: { reference } })
    .then((res): PurchaseState => (res.status === "Paid" ? "Paid" : "Pending"))
    .catch((e: unknown): PurchaseState => {
      if (e instanceof ApiError && (e.status === 400 || e.status === 401 || e.status === 403 || e.status === 404)) return "Unavailable";
      return "Pending";
    })
    .finally(() => inFlight.delete(reference));
  inFlight.set(reference, request);
  return request;
}

/** Confirms a credit purchase after the payment page sends the browser back, checking again for about 30 seconds. */
function usePurchaseReturn(onPaid: () => void): PurchaseState {
  const [state, setState] = useState<PurchaseState>(null);
  const onPaidRef = useRef(onPaid);
  useEffect(() => {
    onPaidRef.current = onPaid;
  });

  useEffect(() => {
    const params = new URLSearchParams(window.location.search);
    const reference = params.get("reference") || params.get("trxref");
    if (!reference) return;
    let cancelled = false;
    let timer: number | undefined;
    const until = Date.now() + RECHECK_FOR_MS;

    async function check() {
      const next = await verifyPurchase(reference!);
      if (cancelled) return;
      if (next === "Pending" && Date.now() < until) {
        setState("Checking");
        timer = window.setTimeout(check, RECHECK_EVERY_MS);
        return;
      }
      setState(next);
      if (next === "Paid") {
        onPaidRef.current();
        // Drop the reference so a refresh doesn't check the same payment again.
        window.history.replaceState(null, "", window.location.pathname);
      }
    }
    void check();
    return () => {
      cancelled = true;
      window.clearTimeout(timer);
    };
  }, []);

  return state;
}

function PurchaseNotice({ state }: { state: PurchaseState }) {
  switch (state) {
    case null:
      return null;
    case "Paid":
      return <Notice tone="success">Credit added. Your new balance is below.</Notice>;
    case "Checking":
      return <Notice>Confirming your payment. This page checks again every few seconds.</Notice>;
    case "Unavailable":
      return <Notice tone="warning">We couldn&apos;t check this payment. Reopen this page later, or contact us if your credit doesn&apos;t arrive.</Notice>;
    default:
      return <Notice tone="warning">Still confirming your payment. It can take a few minutes: refresh this page to check again.</Notice>;
  }
}

// ---------- Page ----------

export default function SmsSettingsPage() {
  const { data, error, reload, setData } = useApi<SmsOverview>("/api/sms");
  const purchase = usePurchaseReturn(reload);

  if (!data) {
    return (
      <div>
        <PageHeader title="Text messages (SMS)" back="/dashboard/settings" />
        <PurchaseNotice state={purchase} />
        {error?.status === 403 ? (
          <Panel>
            <p className="font-display text-lg font-bold text-ink">Ask the store owner</p>
            <p className="mt-1 max-w-prose text-sm text-ink-2">Only the store owner and admins can manage text messages and SMS credit.</p>
          </Panel>
        ) : error ? (
          <ApiErrorView error={error} onRetry={reload} />
        ) : (
          <PageLoader rows={3} />
        )}
      </div>
    );
  }

  return (
    <div className="space-y-6">
      <PageHeader title="Text messages (SMS)" back="/dashboard/settings" subtitle="Text your customers when their order changes." />
      <PurchaseNotice state={purchase} />
      {!data.enabled && <Notice tone="warning">SMS isn&apos;t available yet. You can choose what to text now; buying credit opens once SMS is switched on.</Notice>}
      <Balance data={data} />
      {data.enabled && <BuyCredit data={data} />}
      <TypeSwitches data={data} onSaved={setData} />
      <RecentSends data={data} />
      <Ledger data={data} />
    </div>
  );
}

function Balance({ data }: { data: SmsOverview }) {
  return (
    <Panel>
      <div className="flex flex-wrap items-end justify-between gap-x-6 gap-y-3">
        <div>
          <p className="text-sm text-muted">SMS credit</p>
          <p className="font-display text-3xl font-bold text-ink num">{formatMoney(data.balanceMinor, data.currency)}</p>
          <p className="mt-1 text-sm text-ink-2">About {data.textsLeft.toLocaleString("en")} {data.textsLeft === 1 ? "text" : "texts"} left</p>
        </div>
        <p className="text-sm text-ink-2">
          {formatMoney(data.priceMinor, data.currency)} per text (each 160 characters)
        </p>
      </div>
      {data.lowBalance && (
        <div className="mt-4">
          <Notice tone="warning">Your SMS credit is running low. Texts stop when it runs out; email and WhatsApp carry on.</Notice>
        </div>
      )}
    </Panel>
  );
}

function BuyCredit({ data }: { data: SmsOverview }) {
  const auth = useAuth();
  const canBuy = auth?.tenant?.role === "Owner" && !auth?.support;
  const [amount, setAmount] = useState(String(PRESETS[0] / 100));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | string | null>(null);
  const minor = toMinor(amount);
  const inRange = minor !== null && minor >= data.minTopUpMinor && minor <= data.maxTopUpMinor;
  const presets = PRESETS.filter((p) => p >= data.minTopUpMinor && p <= data.maxTopUpMinor);

  async function buy(e: FormEvent) {
    e.preventDefault();
    if (!inRange || minor === null) {
      setError(`Choose an amount from ${formatMoney(data.minTopUpMinor, data.currency)} to ${formatMoney(data.maxTopUpMinor, data.currency)}.`);
      return;
    }
    setBusy(true);
    setError(null);
    try {
      const res = await api<{ authorizationUrl: string }>("/api/sms/purchases", { method: "POST", body: { amountMinor: minor } });
      window.location.assign(res.authorizationUrl);
    } catch (err) {
      setError(toApiError(err));
      setBusy(false);
    }
  }

  return (
    <Panel>
      <h2 className="font-display text-lg font-bold text-ink">Buy credit</h2>
      {!canBuy ? (
        <p className="mt-1 text-sm text-ink-2">Only the store owner can buy SMS credit.</p>
      ) : (
        <form onSubmit={buy} className="mt-3 space-y-4">
          <div className="flex flex-wrap gap-2" role="group" aria-label="Amount">
            {presets.map((p) => (
              <button
                key={p}
                type="button"
                aria-pressed={minor === p}
                onClick={() => setAmount(String(p / 100))}
                className={cx(
                  "min-h-11 rounded-full border px-4 text-sm font-semibold num",
                  minor === p ? "border-ink bg-ink text-surface" : "border-line-strong bg-surface text-ink hover:border-ink-2",
                )}
              >
                {formatMoney(p, data.currency)}
              </button>
            ))}
          </div>
          <Input
            label="Amount (₦)"
            inputMode="decimal"
            value={amount}
            onChange={(e) => setAmount(e.target.value)}
            hint={`From ${formatMoney(data.minTopUpMinor, data.currency)} to ${formatMoney(data.maxTopUpMinor, data.currency)}${
              inRange && data.priceMinor > 0 ? `. About ${Math.floor(minor! / data.priceMinor).toLocaleString("en")} texts.` : "."
            }`}
          />
          <ErrorBox error={error} />
          <Button type="submit" loading={busy} disabled={!inRange} className="w-full sm:w-auto">
            Pay {inRange ? formatMoney(minor, data.currency) : ""}
          </Button>
        </form>
      )}
    </Panel>
  );
}

function TypeSwitches({ data, onSaved }: { data: SmsOverview; onSaved: (d: SmsOverview) => void }) {
  const auth = useAuth();
  const readOnly = !!auth?.support;
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  async function change(type: SmsType, on: boolean) {
    const enabledTypes = data.types.filter((t) => (t.type === type ? on : t.enabled)).map((t) => t.type);
    setBusy(true);
    setError(null);
    try {
      onSaved(await api<SmsOverview>("/api/sms/settings", { method: "PUT", body: { enabledTypes } }));
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Panel className="space-y-4">
      <div>
        <h2 className="font-display text-lg font-bold text-ink">What to text</h2>
        <p className="mt-1 max-w-prose text-sm text-ink-2">
          Texts go out in addition to email and WhatsApp. None are sent between 21:00 and 07:00: they wait until the morning. Each
          160-character page is charged only when the text is sent, and failed texts are refunded.
        </p>
      </div>
      {data.types.map((t) => (
        <Toggle key={t.type} label={t.label} checked={t.enabled} disabled={busy || readOnly} onChange={(v) => change(t.type, v)} />
      ))}
      {error && <ApiErrorView error={error} />}
    </Panel>
  );
}

function costLabel(m: SmsMessage, currency: string) {
  if (m.chargedMinor > 0) return formatMoney(m.chargedMinor, currency);
  if (m.status === "Failed" || m.status === "Refused" || m.status === "Expired") return "Not charged";
  return `About ${formatMoney(m.costMinor, currency)}`;
}

function MessageRow({ m, currency }: { m: SmsMessage; currency: string }) {
  return (
    <li className="flex items-start justify-between gap-3 px-4 py-3">
      <div className="min-w-0">
        <p className="text-sm break-words text-ink">{m.text}</p>
        <p className="mt-0.5 text-xs text-muted">
          {formatDate(m.sentAt ?? m.createdAt)} · {m.to} · {costLabel(m, currency)}
          {m.pages > 1 && ` · ${m.pages} pages`}
        </p>
        {m.error && <p className="mt-0.5 text-xs text-hibiscus-deep">{m.error}</p>}
      </div>
      <Badge tone={STATUS_TONE[m.status] ?? "neutral"}>{m.status}</Badge>
    </li>
  );
}

function RecentSends({ data }: { data: SmsOverview }) {
  const [page, setPage] = useState<number | null>(null);
  const all = useApi<SmsMessagePage>(page ? `/api/sms/messages?page=${page}` : null);
  const items = page ? (all.data?.items ?? []) : data.recent;
  const pages = all.data ? Math.max(1, Math.ceil(all.data.total / all.data.pageSize)) : 1;

  return (
    <section>
      <div className="mb-3 flex min-h-11 items-end justify-between gap-3">
        <h2 className="font-display text-lg font-bold text-ink">{page ? "All texts" : "Recent texts"}</h2>
        {(page || data.recent.length > 0) && (
          <Button variant="ghost" onClick={() => setPage(page ? null : 1)}>
            {page ? "Show recent" : "See all"}
          </Button>
        )}
      </div>
      {page && all.error && <ApiErrorView error={all.error} onRetry={all.reload} />}
      {page && !all.data && !all.error ? (
        <PageLoader rows={3} />
      ) : items.length === 0 ? (
        <p className="text-sm text-muted">No texts sent yet.</p>
      ) : (
        <ul className={listClass}>
          {items.map((m) => (
            <MessageRow key={m.id} m={m} currency={data.currency} />
          ))}
        </ul>
      )}
      {page && pages > 1 && (
        <nav className="mt-3 flex items-center justify-between gap-3 text-sm" aria-label="Pages">
          <Button variant="secondary" disabled={page <= 1} onClick={() => setPage(page - 1)}>
            Previous
          </Button>
          <span className="text-muted">
            Page {page} of {pages}
          </span>
          <Button variant="secondary" disabled={page >= pages} onClick={() => setPage(page + 1)}>
            Next
          </Button>
        </nav>
      )}
    </section>
  );
}

function Ledger({ data }: { data: SmsOverview }) {
  return (
    <section>
      <h2 className="mb-3 font-display text-lg font-bold text-ink">Credit history</h2>
      {data.ledger.length === 0 ? (
        <p className="text-sm text-muted">No credit bought or used yet.</p>
      ) : (
        <ul className={listClass}>
          {data.ledger.map((l) => (
            <li key={l.id} className="flex items-start justify-between gap-3 px-4 py-3">
              <div className="min-w-0">
                <p className="text-sm font-medium text-ink">{LEDGER_LABEL[l.kind] ?? l.kind}</p>
                <p className="mt-0.5 text-xs text-muted">
                  {formatDate(l.createdAt)}
                  {l.note && ` · ${l.note}`}
                </p>
              </div>
              <div className="shrink-0 text-right">
                <p className={cx("text-sm font-semibold num", l.amountMinor < 0 ? "text-ink-2" : "text-leaf-deep")}>
                  {l.amountMinor < 0 ? "−" : "+"}
                  {formatMoney(Math.abs(l.amountMinor), data.currency)}
                </p>
                <p className="text-xs text-muted num">Balance {formatMoney(l.balanceAfterMinor, data.currency)}</p>
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
