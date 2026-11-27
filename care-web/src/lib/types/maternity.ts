// Wave 4, CareLink module 4c item 4: maternity (clinical; doctors, nurses and midwives, the medical director).

export type PregnancyStatus = "Active" | "Delivered" | "Ended";
export type DeliveryMode = "Vaginal" | "AssistedVaginal" | "Caesarean";
export type BabyOutcome = "LiveBirth" | "Stillbirth" | "NeonatalDeath";

export interface PregnancySummaryDto {
  id: string;
  patientId: string;
  lmp: string | null;
  edd: string;
  gravida: number | null;
  parity: number | null;
  status: PregnancyStatus;
  gestationDays: number | null;
  bookedAt: string;
  visits: number;
  riskFlags: string[];
}

export interface AntenatalVisitDto {
  id: string;
  visitDate: string;
  gestationDays: number;
  gestation: string;
  fundalHeightCm: number | null;
  foetalHeartRate: number | null;
  systolic: number | null;
  diastolic: number | null;
  weightKg: number | null;
  urinalysis: string | null;
  notes: string | null;
  flags: string[];
  recordedByName: string;
  recordedAt: string;
  reviewedByName: string | null;
  reviewedAt: string | null;
}

export interface DeliveryBabyDto {
  sex: "Female" | "Male";
  weightGrams: number | null;
  apgar1: number | null;
  apgar5: number | null;
  outcome: BabyOutcome;
}

export interface DeliveryDto {
  deliveredAt: string;
  gestationDays: number;
  gestation: string;
  mode: DeliveryMode;
  babies: DeliveryBabyDto[];
  motherCondition: string | null;
  notes: string | null;
  recordedByName: string;
  recordedAt: string;
}

export interface PostnatalCheckDto {
  id: string;
  checkDate: string;
  daysAfterDelivery: number;
  systolic: number | null;
  diastolic: number | null;
  temperatureC: number | null;
  motherNotes: string | null;
  babyNotes: string | null;
  flags: string[];
  recordedByName: string;
  recordedAt: string;
}

export interface AntenatalCardDto {
  id: string;
  patientId: string;
  patientNumber: string;
  patientName: string;
  ageYears: number;
  lmp: string | null;
  edd: string;
  gravida: number | null;
  parity: number | null;
  status: PregnancyStatus;
  gestationDays: number | null;
  gestation: string | null;
  notes: string | null;
  endReason: string | null;
  bookedAt: string;
  bookedByName: string;
  visits: AntenatalVisitDto[];
  delivery: DeliveryDto | null;
  postnatalChecks: PostnatalCheckDto[];
  riskFlags: string[];
}

export interface PortalAntenatalVisitDto {
  visitDate: string;
  gestation: string;
  fundalHeightCm: number | null;
  foetalHeartRate: number | null;
  systolic: number | null;
  diastolic: number | null;
  weightKg: number | null;
  urinalysis: string | null;
  notes: string | null;
  flags: string[];
}

export interface PortalAntenatalCardDto {
  id: string;
  lmp: string | null;
  edd: string;
  status: PregnancyStatus;
  visits: PortalAntenatalVisitDto[];
}

export const PREGNANCY_STATUS: Record<PregnancyStatus, { label: string; tone: "scrub" | "pass" | "neutral" }> = {
  Active: { label: "Antenatal", tone: "scrub" },
  Delivered: { label: "Delivered", tone: "pass" },
  Ended: { label: "Ended", tone: "neutral" },
};

export const DELIVERY_MODES: { value: DeliveryMode; label: string }[] = [
  { value: "Vaginal", label: "Vaginal" },
  { value: "AssistedVaginal", label: "Assisted vaginal" },
  { value: "Caesarean", label: "Caesarean section" },
];

export const BABY_OUTCOMES: { value: BabyOutcome; label: string }[] = [
  { value: "LiveBirth", label: "Live birth" },
  { value: "Stillbirth", label: "Stillbirth" },
  { value: "NeonatalDeath", label: "Neonatal death" },
];

/** "32w 4d" from days. */
export function gestationLabel(days: number): string {
  return `${Math.floor(days / 7)}w ${days % 7}d`;
}

/** Blood pressure as "145/92", or a dash. */
export function bp(systolic: number | null, diastolic: number | null): string {
  return systolic || diastolic ? `${systolic ?? "–"}/${diastolic ?? "–"}` : "–";
}
