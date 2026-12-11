"use client";

import { useState } from "react";
import { PlanTransferPanel } from "@/components/plan-transfer";
import { Button, Card, ErrorBox, Input, Notice, UsageMeter } from "@/components/ui";
import { toApiError, type ApiError } from "@/lib/api";
import { naira } from "@/lib/format";
import {
  PAYG_CODE,
  PLACE_FIELD,
  paygCheckout,
  paygTransfer,
  periodTotal,
  topUpTotal,
  usedOf,
  type PaygPlaces,
  type PaygStatus,
  type PaygUnit,
} from "@/lib/payg";
import type { BankTransfer } from "@/lib/plan-payment";

const LABELS: Record<string, Record<PaygUnit, string>> = {
  school: { students: "Students", team_seats: "Staff logins", patients: "Patients" },
  care: { students: "Students", team_seats: "Staff", patients: "Patients a month" },
};

function day(iso: string) {
  return new Date(iso).toLocaleDateString("en-NG", { day: "numeric", month: "long", year: "numeric", timeZone: "Africa/Lagos" });
}

function whole(value: string): number | undefined {
  if (value.trim() === "") return undefined;
  const n = Number(value);
  return Number.isInteger(n) && n >= 0 ? n : undefined;
}

/** The places a "Top up places" link asked for: ?topup=students&n=3 (unit as the API's places_full answer names it). */
function askedTopUp(): PaygPlaces {
  if (typeof window === "undefined") return {};
  const params = new URLSearchParams(window.location.search);
  const n = whole(params.get("n") ?? "");
  const unit = params.get("topup");
  if (!n || (unit !== "students" && unit !== "staff")) return {};
  return { [unit]: n };
}

/**
 * Pay as you go next to the plans (only while LinkSuite offers it): a period priced from today's headcount (SchoolLink students and
 * staff for the term, CareLink staff and a patient allowance for the month), paid online or by bank transfer; while one runs, paid
 * places against people now and a top-up form at the period's prices. Every amount shown is worked out again on the server.
 */
export function PaygCard({ status, canPay, paymentsEnabled, bank, offerTransfer, onChanged }: {
  status: PaygStatus;
  canPay: boolean;
  paymentsEnabled: boolean;
  bank: BankTransfer | null;
  offerTransfer: boolean;
  onChanged: () => void;
}) {
  const { quote, running } = status;
  const labels = LABELS[quote.product] ?? LABELS.school;
  const units = quote.lines.map((l) => l.unit);
  const period = quote.product === "care" ? "month" : "term";
  const [wanted, setWanted] = useState<PaygPlaces>({});
  // Arrived from a "Top up places" link: the top-up form starts with the places it named. (The card renders only in the browser,
  // after its status loads, so reading the address here is safe.)
  const [extra, setExtra] = useState<PaygPlaces>(askedTopUp);
  const [buyingNext, setBuyingNext] = useState(false);
  const [busy, setBusy] = useState<"period" | "topup" | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [transfer, setTransfer] = useState<{ topUp: boolean; places: PaygPlaces; total: number } | null>(null);

  if (!status.enabled && !running) return null;
  const canBuy = canPay && (paymentsEnabled || !!bank) && offerTransfer;
  const periodAmount = periodTotal(quote, wanted);
  const topUpAmount = running ? topUpTotal(running, extra) : 0;

  async function pay(topUp: boolean) {
    const places = topUp ? extra : wanted;
    const total = topUp ? topUpAmount : periodAmount;
    setError(null);
    if (bank) {
      setTransfer({ topUp, places, total });
      return;
    }
    setBusy(topUp ? "topup" : "period");
    try {
      const res = await paygCheckout(places, topUp);
      window.location.assign(res.authorizationUrl);
    } catch (e) {
      setError(toApiError(e));
      setBusy(null);
    }
  }

  const periodForm = (
    <div className="space-y-4">
      <div className="grid gap-3 sm:grid-cols-2">
        {quote.lines.map((line) => {
          const field = PLACE_FIELD[line.unit];
          const patients = line.unit === "patients";
          return (
            <Input
              key={line.unit}
              type="number"
              inputMode="numeric"
              min={patients ? 1 : line.places}
              label={labels[line.unit]}
              value={wanted[field] ?? line.places}
              disabled={!canPay}
              hint={
                patients
                  ? `${naira(line.unitPriceMinor)} each. Last month you saw ${line.places}; patients over the allowance are charged with next month.`
                  : `${naira(line.unitPriceMinor)} each. You have ${line.places} now; add room to grow if you like.`
              }
              onChange={(e) => setWanted((p) => ({ ...p, [field]: whole(e.target.value) }))}
            />
          );
        })}
      </div>
      <dl className="space-y-1 text-sm">
        {quote.lines.map((line) => {
          const asked = wanted[PLACE_FIELD[line.unit]];
          const n = line.unit === "patients" ? (asked ?? line.places) : Math.max(line.places, asked ?? 0);
          return (
            <div key={line.unit} className="flex justify-between gap-3">
              <dt className="text-slate-700">
                {n} {labels[line.unit].toLowerCase()} × {naira(line.unitPriceMinor)}
              </dt>
              <dd className="tnum">{naira(n * line.unitPriceMinor)}</dd>
            </div>
          );
        })}
        {quote.overageMinor > 0 && (
          <div className="flex justify-between gap-3">
            <dt className="text-slate-700">{quote.overagePatients} patients over last month&apos;s allowance</dt>
            <dd className="tnum">{naira(quote.overageMinor)}</dd>
          </div>
        )}
        <div className="flex justify-between gap-3 border-t border-rule pt-1.5 font-semibold">
          <dt>Total</dt>
          <dd className="tnum">{naira(periodAmount)}</dd>
        </div>
      </dl>
      <p className="text-sm text-muted">
        Runs {running ? "after this one" : "from today"} to {day(quote.periodEnd)}
        {quote.fallbackPeriod ? " (4 months, as no current term is set)" : ""}. The least a {period} costs is {naira(quote.minimumMinor)}.
      </p>
      {canBuy && (
        <Button loading={busy === "period"} disabled={!!busy} onClick={() => pay(false)}>
          {bank ? `Pay ${naira(periodAmount)} by bank transfer` : `Pay ${naira(periodAmount)}`}
        </Button>
      )}
    </div>
  );

  return (
    <Card className="space-y-5">
      <div>
        <h2 className="text-lg font-semibold text-ink">Pay as you go</h2>
        <p className="mt-1 max-w-prose text-sm text-slate-700">
          {quote.product === "care"
            ? "Pay each month for your staff and the patients you expect to see, with every Hospital feature."
            : "Pay each term for the students and staff you have, with every Premium feature."}
        </p>
      </div>

      {running ? (
        <>
          <div className="space-y-3.5">
            <p className="text-sm text-slate-700">Paid to {day(running.periodEnd)}.</p>
            {units.map((unit) => (
              <UsageMeter key={unit} label={labels[unit]} used={usedOf(running.used, unit)} limit={running.paid[unit] ?? 0} />
            ))}
            {running.patientsOver > 0 && (
              <Notice tone="warning">
                {running.patientsOver} patients over your allowance this month. They&apos;re added to your next month&apos;s payment; no one is
                turned away.
              </Notice>
            )}
          </div>
          {canPay && (
            <section aria-labelledby="payg-topup" className="space-y-3">
              <h3 id="payg-topup" className="font-semibold text-ink">
                Add places
              </h3>
              <div className="grid gap-3 sm:grid-cols-2">
                {units.map((unit) => {
                  const field = PLACE_FIELD[unit];
                  return (
                    <Input
                      key={unit}
                      type="number"
                      inputMode="numeric"
                      min={0}
                      label={`More ${labels[unit].toLowerCase()}`}
                      hint={`${naira(running.unitPrices[unit] ?? 0)} each, to ${day(running.periodEnd)}.`}
                      value={extra[field] ?? ""}
                      onChange={(e) => setExtra((p) => ({ ...p, [field]: whole(e.target.value) }))}
                    />
                  );
                })}
              </div>
              {canBuy && (
                <Button loading={busy === "topup"} disabled={!!busy || topUpAmount <= 0} onClick={() => pay(true)}>
                  {topUpAmount > 0 ? `Add places for ${naira(topUpAmount)}` : "Add places"}
                </Button>
              )}
            </section>
          )}
          {status.enabled && canPay && (
            <div>
              {buyingNext ? (
                periodForm
              ) : (
                <Button variant="secondary" onClick={() => setBuyingNext(true)}>
                  Pay for the next {period}
                </Button>
              )}
            </div>
          )}
        </>
      ) : (
        periodForm
      )}

      {!canPay && <p className="text-sm text-muted">{quote.product === "care" ? "The medical director" : "The proprietor"} can pay.</p>}
      {canPay && !paymentsEnabled && !bank && (
        <Notice tone="warning">Payments are unavailable until online payments are set up. Try again later.</Notice>
      )}
      <ErrorBox error={error} />
      {transfer && bank && (
        <PlanTransferPanel
          plan={{ code: PAYG_CODE, name: transfer.topUp ? "extra places" : "Pay as you go", priceMinor: transfer.total, currency: "NGN" }}
          bank={bank}
          claim={(reference) => paygTransfer(transfer.places, transfer.topUp, reference)}
          onClaimed={() => {
            setTransfer(null);
            onChanged();
          }}
          onClose={() => setTransfer(null)}
        />
      )}
    </Card>
  );
}
