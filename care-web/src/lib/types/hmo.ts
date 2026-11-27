// Wave 4, CareLink module 4c item 3: HMO claims (one generic claim file for any HMO). Money in kobo.

export interface HmoProviderDto {
  id: string;
  name: string;
  contactName: string | null;
  phone: string | null;
  claimEmail: string | null;
  /** The clinic's own notes on what the HMO pays. */
  tariff: string | null;
  active: boolean;
}

export interface HmoCoverDto {
  patientId: string;
  providerId: string;
  providerName: string;
  /** The HMO plan. */
  scheme: string;
  memberNumber: string;
  expiresOn: string | null;
  principal: boolean;
  principalName: string | null;
  expired: boolean;
}

export type HmoClaimStatus = "Draft" | "Submitted" | "PartPaid" | "Paid" | "Rejected";

export interface HmoClaimSummaryDto {
  id: string;
  providerId: string;
  providerName: string;
  /** The first day of the claimed month. */
  month: string;
  status: HmoClaimStatus;
  encounters: number;
  totalMinor: number;
  paidMinor: number;
  writtenOffMinor: number;
  outstandingMinor: number;
  createdAt: string;
  submittedAt: string | null;
  closedAt: string | null;
  comment: string | null;
}

export interface HmoClaimServiceDto {
  description: string;
  quantity: number;
  amountMinor: number;
  hmoMinor: number;
}

export interface HmoClaimLineDto {
  id: string;
  billId: string;
  patientId: string;
  patientName: string;
  patientNumber: string;
  memberNumber: string;
  scheme: string | null;
  billNumber: string;
  serviceDate: string;
  diagnosisCodes: string[];
  services: HmoClaimServiceDto[];
  amountMinor: number;
}

export interface HmoClaimEventDto {
  from: HmoClaimStatus;
  to: HmoClaimStatus;
  comment: string | null;
  byName: string;
  at: string;
}

export interface HmoPaymentDto {
  id: string;
  amountMinor: number;
  receivedOn: string;
  method: "Cash" | "Pos" | "Transfer" | "Online";
  reference: string | null;
  recordedByName: string;
  at: string;
}

export interface HmoClaimDto {
  claim: HmoClaimSummaryDto;
  claimEmail: string | null;
  lines: HmoClaimLineDto[];
  events: HmoClaimEventDto[];
  payments: HmoPaymentDto[];
  /** A rejected claim with no payments: its bills that still carry an HMO portion (prompt to move them to the patients). */
  billsToMoveToPatient: number;
}

export interface HmoDebtorDto {
  providerId: string;
  providerName: string;
  openClaims: number;
  claimedMinor: number;
  paidMinor: number;
  outstandingMinor: number;
  draftMinor: number;
  unclaimedMinor: number;
  oldestSubmittedAt: string | null;
}

export interface HmoDebtorsReportDto {
  outstandingMinor: number;
  draftMinor: number;
  unclaimedMinor: number;
  providers: HmoDebtorDto[];
}

export const CLAIM_STATUS: Record<HmoClaimStatus, { label: string; tone: "neutral" | "scrub" | "iodine" | "pass" | "arterial" }> = {
  Draft: { label: "Draft", tone: "neutral" },
  Submitted: { label: "Submitted", tone: "scrub" },
  PartPaid: { label: "Partly paid", tone: "iodine" },
  Paid: { label: "Paid", tone: "pass" },
  Rejected: { label: "Rejected", tone: "arterial" },
};

/** "2026-11-01" → "November 2026". */
export function monthLabel(month: string): string {
  const [y, m] = month.split("-").map(Number);
  return new Date(Date.UTC(y, m - 1, 1)).toLocaleDateString("en-GB", { month: "long", year: "numeric", timeZone: "UTC" });
}

/** The moves a claim's status can make by hand (as the API allows). Rejected only while the HMO has paid nothing: see `nextStatuses`. */
export const NEXT_STATUS: Record<HmoClaimStatus, HmoClaimStatus[]> = {
  Draft: ["Submitted"],
  Submitted: ["PartPaid", "Paid", "Rejected"],
  PartPaid: ["Paid"],
  Paid: [],
  Rejected: [],
};

/** The moves this claim can make: a claim the HMO paid anything towards can't be rejected (close it as paid, writing off the rest). */
export function nextStatuses(claim: HmoClaimSummaryDto): HmoClaimStatus[] {
  return NEXT_STATUS[claim.status].filter((s) => s !== "Rejected" || claim.paidMinor === 0);
}
