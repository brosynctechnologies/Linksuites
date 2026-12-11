import { api } from "@/lib/api";
import type { PendingTransfer } from "@/lib/plan-payment";

/** A price unit, named as the API's limit keys: students, staff logins (owner excluded) and the clinic's monthly patient allowance. */
export type PaygUnit = "students" | "team_seats" | "patients";

export interface PaygLine {
  unit: PaygUnit;
  places: number;
  unitPriceMinor: number;
  amountMinor: number;
}

/** What a new pay-as-you-go period costs now, worked out on the server from today's headcount. */
export interface PaygQuote {
  product: string;
  periodStart: string;
  periodEnd: string;
  /** SchoolLink had no current term (or it ends within two weeks), so the period is 4 months. */
  fallbackPeriod: boolean;
  lines: PaygLine[];
  overageMinor: number;
  overagePatients: number;
  minimumMinor: number;
  totalMinor: number;
  unitPrices: Partial<Record<PaygUnit, number>>;
}

export interface PaygHeadcount {
  students: number;
  staff: number;
  patientsSeen: number;
}

/** A period being used now: places paid (staff without the owner) against people now. */
export interface PaygRunning {
  subscriptionId: string;
  periodStart: string;
  periodEnd: string;
  paid: Partial<Record<PaygUnit, number>>;
  unitPrices: Partial<Record<PaygUnit, number>>;
  used: PaygHeadcount;
  patientsOver: number;
}

export interface PaygStatus {
  enabled: boolean;
  quote: PaygQuote;
  running: PaygRunning | null;
}

/** Places asked for: for a new period, at least today's count of each; for a top-up, how many to add. */
export interface PaygPlaces {
  students?: number;
  staff?: number;
  patients?: number;
}

export const PAYG_CODE = "payg";

/** The request field for each unit. */
export const PLACE_FIELD: Record<PaygUnit, keyof PaygPlaces> = { students: "students", team_seats: "staff", patients: "patients" };

export function usedOf(used: PaygHeadcount, unit: PaygUnit): number {
  return unit === "students" ? used.students : unit === "team_seats" ? used.staff : used.patientsSeen;
}

export function paygCheckout(places: PaygPlaces, topUp: boolean): Promise<{ authorizationUrl: string }> {
  return api(topUp ? "/api/billing/payg/topup/checkout" : "/api/billing/payg/checkout", { method: "POST", body: places });
}

export function paygTransfer(places: PaygPlaces, topUp: boolean, reference: string): Promise<PendingTransfer> {
  return api(topUp ? "/api/billing/payg/topup/transfer" : "/api/billing/payg/transfer", { method: "POST", body: { ...places, reference } });
}

/**
 * A new period's price, as the server works it out: each line at the larger of today's count and the places asked for, plus a clinic's
 * overage, and never below the minimum. The server's figure is the one charged.
 */
export function periodTotal(quote: PaygQuote, places: PaygPlaces): number {
  const sum = quote.lines.reduce((total, line) => {
    const asked = places[PLACE_FIELD[line.unit]];
    const count = line.unit === "patients" ? (asked ?? line.places) : Math.max(line.places, asked ?? 0);
    return total + count * line.unitPriceMinor;
  }, 0);
  return Math.max(sum + quote.overageMinor, quote.minimumMinor);
}

/** A top-up's price: the extra places at the prices frozen on the running period. */
export function topUpTotal(running: PaygRunning, places: PaygPlaces): number {
  return (Object.keys(PLACE_FIELD) as PaygUnit[]).reduce((total, unit) => total + (places[PLACE_FIELD[unit]] ?? 0) * (running.unitPrices[unit] ?? 0), 0);
}
