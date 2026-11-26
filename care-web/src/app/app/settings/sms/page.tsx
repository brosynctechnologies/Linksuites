"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import { api, ApiError, toApiError } from "@/lib/api";
import { useAuth } from "@/lib/auth";
import { useCare } from "@/lib/care-me";
import { formatStamp } from "@/lib/format";
import { useApi } from "@/lib/use-api";
import {
  ApiErrorView,
  Badge,
  Button,
  Card,
  ErrorBox,
  Input,
  NoAccess,
  Notice,
  PageHeader,
  PageLoader,
  SectionTitle,
  Toggle,
  cx,
  panelClass,
  type BadgeTone,
} from "@/components/ui";

/** Kobo as naira, keeping the kobo when there are any: ₦1,500 or ₦4.50. */
function formatMoney(minor: number, currency = "NGN"): string {
  const whole = minor % 100 === 0;
  const amount = (minor / 100).toLocaleString("en-NG", { minimumFractionDigits: whole ? 0 : 2, maximumFractionDigits: 2 });
  return currency === "NGN" ? `₦${amount}` : `${currency} ${amount}`;
}

/** Naira typed by a person ("1,500", "1500.5") to kobo; null when it isn't an amount. */
function toMinor(input: string): number | null {
  const s = input.replace(/[₦,\s]/g, "");
  if (!/^\d+(\.\d{1,2})?$/.test(s)) return null;
  return Math.round(Number(s) * 100);
}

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

const STATUS_TONE: Record<SmsStatus, BadgeTone> = {
  Queued: "neutral",
  Sending: "iodine",
  Sent: "pass",
  Failed: "arterial",
  Refused: "arterial",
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
  // Leadership (Owner and Admin); a support view of them can look but not change anything.
  const canView = useCare().access.isLeadership;
  const { data, error, reload, setData } = useApi<SmsOverview>(canView ? "/api/sms" : null);
  const purchase = usePurchaseReturn(reload);

  if (!canView || error?.status === 403) {
    return (
      <div className="max-w-3xl">
        <PageHeader title="Text messages (SMS)" back="/app/settings" />
        <NoAccess text="Only the medical director and clinic admins can manage text messages and SMS credit." />
      </div>
    );
  }

  if (!data) {
    return (
      <div className="max-w-3xl">
        <PageHeader title="Text messages (SMS)" back="/app/settings" />
        <PurchaseNotice state={purchase} />
        {error ? <ApiErrorView error={error} onRetry={reload} /> : <PageLoader />}
      </div>
    );
  }

  return (
    <div className="max-w-3xl space-y-6">
      <PageHeader title="Text messages (SMS)" back="/app/settings" subtitle="Text patients a reminder before their appointment." />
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
    <Card>
      <div className="flex flex-wrap items-end justify-between gap-x-6 gap-y-3">
        <div>
          <p className="text-sm text-muted">SMS credit</p>
          <p className="tnum text-3xl font-semibold text-ink">{formatMoney(data.balanceMinor, data.currency)}</p>
          <p className="mt-1 text-sm text-slate-600">
            About {data.textsLeft.toLocaleString("en")} {data.textsLeft === 1 ? "text" : "texts"} left
          </p>
        </div>
        <p className="text-sm text-slate-600">{formatMoney(data.priceMinor, data.currency)} per text (each 160 characters)</p>
      </div>
      {data.lowBalance && (
        <div className="mt-4">
          <Notice tone="warning">Your SMS credit is running low. Texts stop when it runs out; email and WhatsApp carry on.</Notice>
        </div>
      )}
    </Card>
  );
}

function BuyCredit({ data }: { data: SmsOverview }) {
  // The medical director only (a support view can't pay).
  const { access } = useCare();
  const canBuy = access.isDirector && !access.readOnly;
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
    <Card>
      <SectionTitle>Buy credit</SectionTitle>
      {!canBuy ? (
        <p className="text-sm text-slate-600">Only the medical director can buy SMS credit.</p>
      ) : (
        <form onSubmit={buy} className="space-y-4">
          <div className="flex flex-wrap gap-2" role="group" aria-label="Amount">
            {presets.map((p) => (
              <button
                key={p}
                type="button"
                aria-pressed={minor === p}
                onClick={() => setAmount(String(p / 100))}
                className={cx(
                  "tnum min-h-10 rounded-full border px-4 text-sm font-semibold",
                  minor === p ? "border-scrub bg-scrub text-white" : "border-rule bg-surface text-ink hover:border-slate-400",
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
            Pay {inRange ? formatMoney(minor!, data.currency) : ""}
          </Button>
        </form>
      )}
    </Card>
  );
}

function TypeSwitches({ data, onSaved }: { data: SmsOverview; onSaved: (d: SmsOverview) => void }) {
  const readOnly = !!useAuth()?.support;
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
    <Card className="space-y-4">
      <div>
        <h2 className="font-semibold text-ink">What to text</h2>
        <p className="mt-1 max-w-prose text-sm text-slate-600">
          Texts go out in addition to email and WhatsApp. None are sent between 21:00 and 07:00: they wait until the morning. Each
          160-character page is charged only when the text is sent, and failed texts are refunded.
        </p>
        <p className="mt-2 max-w-prose text-sm text-slate-600">
          Texts never contain clinical details, so a phone that someone else sees gives nothing away.
        </p>
      </div>
      {data.types.map((t) => (
        <Toggle key={t.type} label={t.label} checked={t.enabled} disabled={busy || readOnly} onChange={(v) => change(t.type, v)} />
      ))}
      {error && <ApiErrorView error={error} />}
    </Card>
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
          {formatStamp(m.sentAt ?? m.createdAt)} · {m.to} · {costLabel(m, currency)}
          {m.pages > 1 && ` · ${m.pages} pages`}
        </p>
        {m.error && <p className="mt-0.5 text-xs text-arterial">{m.error}</p>}
      </div>
      <Badge tone={STATUS_TONE[m.status] ?? "neutral"}>{m.status}</Badge>
    </li>
  );
}

function RecentSends({ data }: { data: SmsOverview }) {
  const [page, setPage] = useState<number | null>(null);
  const all = useApi<SmsMessagePage>(page ? `/api/sms/messages?page=${page}` : null);
  const items = page ? (all.data?.items ?? []) : data.recent;

  return (
    <section>
      <SectionTitle
        action={
          (page || data.recent.length > 0) && (
            <Button variant="ghost" onClick={() => setPage(page ? null : 1)}>
              {page ? "Show recent" : "See all"}
            </Button>
          )
        }
      >
        {page ? "All texts" : "Recent texts"}
      </SectionTitle>
      {page && all.error && <ApiErrorView error={all.error} onRetry={all.reload} />}
      {page && !all.data && !all.error ? (
        <PageLoader />
      ) : items.length === 0 ? (
        <p className="text-sm text-muted">No texts sent yet.</p>
      ) : (
        <ul className={cx(panelClass, "divide-y divide-rule-soft")}>
          {items.map((m) => (
            <MessageRow key={m.id} m={m} currency={data.currency} />
          ))}
        </ul>
      )}
      {page && all.data && <Pager page={page} pageSize={all.data.pageSize} total={all.data.total} onPage={setPage} />}
    </section>
  );
}

function Ledger({ data }: { data: SmsOverview }) {
  return (
    <section>
      <SectionTitle>Credit history</SectionTitle>
      {data.ledger.length === 0 ? (
        <p className="text-sm text-muted">No credit bought or used yet.</p>
      ) : (
        <ul className={cx(panelClass, "divide-y divide-rule-soft")}>
          {data.ledger.map((l) => (
            <li key={l.id} className="flex items-start justify-between gap-3 px-4 py-3">
              <div className="min-w-0">
                <p className="text-sm font-medium text-ink">{LEDGER_LABEL[l.kind] ?? l.kind}</p>
                <p className="mt-0.5 text-xs text-muted">
                  {formatStamp(l.createdAt)}
                  {l.note && ` · ${l.note}`}
                </p>
              </div>
              <div className="shrink-0 text-right">
                <p className={cx("tnum text-sm font-semibold", l.amountMinor < 0 ? "text-slate-700" : "text-pass")}>
                  {l.amountMinor < 0 ? "−" : "+"}
                  {formatMoney(Math.abs(l.amountMinor), data.currency)}
                </p>
                <p className="tnum text-xs text-muted">Balance {formatMoney(l.balanceAfterMinor, data.currency)}</p>
              </div>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

function Pager({ page, pageSize, total, onPage }: { page: number; pageSize: number; total: number; onPage: (p: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / pageSize));
  if (pages <= 1) return null;
  return (
    <nav className="mt-3 flex items-center justify-between gap-3 text-sm" aria-label="Pages">
      <Button variant="secondary" disabled={page <= 1} onClick={() => onPage(page - 1)}>
        Previous
      </Button>
      <span className="text-muted">
        Page {page} of {pages}
      </span>
      <Button variant="secondary" disabled={page >= pages} onClick={() => onPage(page + 1)}>
        Next
      </Button>
    </nav>
  );
}
