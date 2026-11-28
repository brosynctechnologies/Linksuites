"use client";

import Link from "next/link";
import { useState } from "react";
import { ConfirmDialog } from "@/components/confirm";
import { RequireArea } from "@/components/console";
import { FilterBar, FilterInput, FilterSelect } from "@/components/filters";
import { DownloadIcon } from "@/components/icons";
import { useToast } from "@/components/toast";
import { Button, EmptyState, ErrorPanel, Input, Loading, Mono, PageHeader, Pager, Panel, ProductChip, Select, StatusBadge, TableScroll, Textarea } from "@/components/ui";
import { api, apiBlob, saveBlob, toApiError, type ApiError } from "@/lib/api";
import { lagosDayBound, money, possessive, stamp, todayLagos } from "@/lib/format";
import { PRODUCTS } from "@/lib/products";
import type { Paged, PaymentRow, PlanRefundResult } from "@/lib/types";
import { qs, useApi } from "@/lib/use-api";
import { useUrlFilters } from "@/lib/use-filters";

const PAGE_SIZE = 50;
const KEYS = ["product", "status", "from", "to"] as const;
const PROVIDER_LABEL: Record<string, string> = { paystack: "Paystack", opay: "OPay", transfer: "Bank transfer" };

export default function PaymentsPage() {
  return (
    <RequireArea area="money">
      <Payments />
    </RequireArea>
  );
}

function Payments() {
  const toast = useToast();
  const f = useUrlFilters(KEYS);
  const { product, status, from, to } = f.values;
  const filter = { product, status, from: from ? lagosDayBound(from, "start") : "", to: to ? lagosDayBound(to, "end") : "" };
  const { data, error, loading, reload } = useApi<Paged<PaymentRow>>(`/api/platform/payments${qs({ ...filter, page: f.page, pageSize: PAGE_SIZE })}`);
  const [downloading, setDownloading] = useState(false);
  const [csvError, setCsvError] = useState<ApiError | null>(null);
  const [refunding, setRefunding] = useState<PaymentRow | null>(null);

  async function downloadCsv() {
    setDownloading(true);
    setCsvError(null);
    try {
      const blob = await apiBlob(`/api/platform/payments.csv${qs(filter)}`, { accept: "text/csv" });
      saveBlob(blob, `payments-${from || "all"}-to-${to || todayLagos()}.csv`);
      toast("CSV downloaded");
    } catch (e) {
      setCsvError(toApiError(e));
    } finally {
      setDownloading(false);
    }
  }

  return (
    <>
      <PageHeader
        title="Payments"
        subtitle="Every payment through the platform: plan subscriptions, course sales, short-let stays and boosts. Collected is money actually received, less refunds, for every source; unpaid rows collect nothing. A paid plan payment can be refunded once, in full or in part."
        action={
          <Button variant="secondary" onClick={downloadCsv} loading={downloading}>
            <DownloadIcon className="h-4 w-4" /> Download CSV
          </Button>
        }
      />
      <FilterBar onClear={f.clear} active={f.active}>
        <FilterSelect
          label="Product"
          value={product}
          onChange={(v) => f.set({ product: v })}
          options={[{ value: "", label: "All products" }, ...PRODUCTS.map((p) => ({ value: p.key, label: p.name }))]}
        />
        <FilterInput label="Status" value={status} onCommit={(v) => f.set({ status: v })} placeholder="e.g. Succeeded" className="basis-36" />
        <FilterInput label="From" type="date" value={from} onCommit={(v) => f.set({ from: v })} />
        <FilterInput label="To" type="date" value={to} onCommit={(v) => f.set({ to: v })} />
      </FilterBar>
      {csvError && <ErrorPanel error={csvError} className="mb-3" />}

      <Panel flush>
        {error && <ErrorPanel error={error} onRetry={reload} className="m-3" />}
        {!data && !error && <Loading />}
        {data && data.items.length === 0 && (
          <EmptyState
            title={f.active ? "No payments match these filters" : "No payments yet"}
            text="Filter by product, an exact status word (as shown in the Status column), or a date range in Lagos time."
          />
        )}
        {data && data.items.length > 0 && (
          <>
            <TableScroll label="Payments">
              <table className="data-table min-w-[1300px]" aria-busy={loading || undefined}>
                <thead>
                  <tr>
                    <th>Created</th>
                    <th>Kind</th>
                    <th>Product</th>
                    <th>Business</th>
                    <th>Status</th>
                    <th>Reference</th>
                    <th>Provider</th>
                    <th>Paid</th>
                    <th className="num">Amount</th>
                    <th className="num">Refunded</th>
                    <th className="num">Collected</th>
                    <th>
                      <span className="sr-only">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {data.items.map((p) => (
                    <tr key={`${p.kind}-${p.id}`}>
                      <td className="tnum">{stamp(p.createdAt)}</td>
                      <td>{p.kind}</td>
                      <td>{p.product ? <ProductChip product={p.product} /> : "—"}</td>
                      <td className="max-w-56">
                        <Link href={`/businesses/${p.businessId}`} className="underline decoration-line underline-offset-2 hover:decoration-graphite">
                          {p.businessName || "(unnamed)"}
                        </Link>
                      </td>
                      <td>
                        <StatusBadge status={p.status} />
                        {p.refundPending && <span className="block text-xs text-muted">Refund not yet confirmed by {PROVIDER_LABEL[p.provider] ?? p.provider}</span>}
                      </td>
                      <td>{p.reference ? <Mono>{p.reference}</Mono> : "—"}</td>
                      <td>{PROVIDER_LABEL[p.provider] ?? p.provider}</td>
                      <td className="tnum">{stamp(p.paidAt)}</td>
                      <td className="num">{money(p.amountMinor, p.currency)}</td>
                      <td className="num">{p.refundedMinor > 0 ? money(-p.refundedMinor, p.currency) : "—"}</td>
                      <td className="num font-medium">{money(p.collectedMinor, p.currency)}</td>
                      <td className="whitespace-nowrap">
                        {p.kind === "Subscription" && p.status === "Succeeded" && (
                          <Button variant="secondary" onClick={() => setRefunding(p)}>
                            Refund
                          </Button>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
            <Pager page={data.page} pageSize={data.pageSize} total={data.total} onPage={(p) => f.set({ page: p })} />
          </>
        )}
      </Panel>

      {refunding && (
        <RefundDialog
          payment={refunding}
          onClose={() => setRefunding(null)}
          onDone={(result) => {
            setRefunding(null);
            toast(
              result.planOutcome === "failed"
                ? "Refunded, but the plan change didn't save. Finance has been emailed: change the plan by hand and tell the owner."
                : result.refundPending
                ? `Refund sent. ${PROVIDER_LABEL[refunding.provider] ?? refunding.provider} hasn't confirmed it yet; it is being checked.`
                : result.planOutcome === "ended"
                  ? "Refunded, plan ended"
                  : result.planOutcome === "shortened"
                    ? "Refunded, plan shortened"
                    : "Refunded",
            );
            reload();
          }}
        />
      )}
    </>
  );
}

/**
 * Refund a paid plan payment once: the whole payment or part of it, with a reason (emailed to the owner). The plan ends now, or keeps
 * running until its end, shortened by the refunded share. A bank-transfer payment is sent back by hand, so a note says how.
 */
function RefundDialog({ payment, onClose, onDone }: { payment: PaymentRow; onClose: () => void; onDone: (r: PlanRefundResult) => void }) {
  const full = payment.amountMinor / 100;
  const [amount, setAmount] = useState(String(full));
  const [plan, setPlan] = useState<"end" | "prorate">("end");
  const [note, setNote] = useState("");
  const manual = payment.provider === "transfer";
  const amountNum = Number(amount.replace(/,/g, ""));
  const amountMinor = Math.round(amountNum * 100);
  const amountOk = amount.trim() !== "" && Number.isFinite(amountNum) && amountMinor > 0 && amountMinor <= payment.amountMinor;
  const noteOk = !manual || (note.trim().length >= 10 && note.trim().length <= 300);
  const provider = PROVIDER_LABEL[payment.provider] ?? payment.provider;

  return (
    <ConfirmDialog
      open
      onClose={onClose}
      title="Refund plan payment"
      effect={
        <>
          Refunds {amountOk ? money(amountMinor, payment.currency) : "part"} of {possessive(payment.businessName || "the business")} plan payment of{" "}
          {money(payment.amountMinor, payment.currency)} (reference <Mono>{payment.reference ?? ""}</Mono>){" "}
          {manual ? "that came by bank transfer: send the money back from the company account yourself, then record it here." : `through ${provider}.`} A
          payment can be refunded only once. The owner gets an email with your reason.
        </>
      }
      confirmLabel="Refund"
      danger
      reason
      reasonHint="Emailed to the business owner and saved in the audit log with your name."
      fields={["amountMinor", "plan", "note"]}
      canConfirm={amountOk && noteOk}
      onConfirm={async (reason) => {
        const result = await api<PlanRefundResult>(`/api/platform/payments/${payment.id}/refund`, {
          method: "POST",
          body: { reason, plan, amountMinor, note: manual ? note.trim() : undefined },
        });
        onDone(result);
      }}
    >
      {(error) => (
        <div className="space-y-3">
          <Input
            label={`Amount to refund (${payment.currency === "NGN" ? "₦" : payment.currency})`}
            inputMode="decimal"
            value={amount}
            onChange={(e) => setAmount(e.target.value)}
            className="tnum"
            error={error?.field("amountMinor") ?? (amount.trim() && !amountOk ? `Between ${money(1, payment.currency)} and ${money(payment.amountMinor, payment.currency)}.` : undefined)}
            hint={amountMinor === payment.amountMinor ? "The whole payment." : "Part of the payment."}
          />
          <Select label="The plan" value={plan} onChange={(e) => setPlan(e.target.value as "end" | "prorate")} error={error?.field("plan")}>
            <option value="end">Ends now (the business moves to the free plan)</option>
            <option value="prorate">Keeps running until its end, shortened by the refunded share</option>
          </Select>
          {manual && (
            <Textarea
              label="How the money went back"
              value={note}
              onChange={(e) => setNote(e.target.value)}
              counter={{ min: 10, max: 300 }}
              maxLength={350}
              rows={2}
              hint="For example the bank transfer reference and date. Saved in the audit log."
              error={error?.field("note")}
              required
            />
          )}
        </div>
      )}
    </ConfirmDialog>
  );
}
