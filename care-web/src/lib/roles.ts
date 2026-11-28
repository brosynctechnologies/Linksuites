// CareLink roles. The server is the source of truth (it returns 403 and leaves clinical fields out); the UI hides what a role can't
// do and never renders clinical fields for a role without clinical access, even if they were present.
//
// Clinic role labels (global constraints):
//   Medical director = Owner (clinical role Doctor by default; always has clinical access)
//   Admin            = Admin (clinical role optional; only the medical director gives an admin one)
//   Doctor           = Staff + Doctor
//   Nurse            = Staff + Nurse
//   Front desk       = Staff + FrontDesk
//   Cashier          = Accountant (never a clinical role)
//   Lab scientist    = Staff + LabScientist (wave 4: the lab's orders only, no clinical access)
//   Pharmacist       = Staff + Pharmacist (wave 4: stock and dispensing only, no clinical access)
// "Clinical access" = Owner, or a clinical role of Doctor or Nurse (never the cashier, never a support view).

import type { CareMeDto, ClinicalRole, Role } from "./types";

export const CLINICAL_ROLES: { value: ClinicalRole; label: string }[] = [
  { value: "Doctor", label: "Doctor" },
  { value: "Nurse", label: "Nurse or midwife" },
  { value: "FrontDesk", label: "Front desk" },
  { value: "LabScientist", label: "Lab scientist" },
  { value: "Pharmacist", label: "Pharmacist" },
  { value: "None", label: "None" },
];

export function clinicalRoleLabel(c: ClinicalRole | null | undefined): string {
  return CLINICAL_ROLES.find((r) => r.value === c)?.label ?? "None";
}

/** The clinic's word for a member: "Medical director", "Admin" (with "doctor" or "nurse" when they have one), "Doctor", "Cashier"... */
export function careRoleLabel(memberRole: Role | string | null | undefined, clinicalRole?: ClinicalRole | null): string {
  switch (memberRole) {
    case "Owner":
      return "Medical director";
    case "Admin":
      return clinicalRole === "Doctor" ? "Admin and doctor" : clinicalRole === "Nurse" ? "Admin and nurse" : "Admin";
    case "Accountant":
      return "Cashier";
    case "Staff":
      if (clinicalRole === "Doctor") return "Doctor";
      if (clinicalRole === "Nurse") return "Nurse";
      if (clinicalRole === "FrontDesk") return "Front desk";
      if (clinicalRole === "LabScientist") return "Lab scientist";
      if (clinicalRole === "Pharmacist") return "Pharmacist";
      return clinicalRole ? "Staff, no clinic role" : "Staff";
    default:
      return "Staff";
  }
}

/** The clinic roles someone can be invited as or moved to, and the platform role plus clinical role each one stores. */
export type ClinicRoleKey = "Admin" | "Doctor" | "Nurse" | "FrontDesk" | "LabScientist" | "Pharmacist" | "Cashier";
export const CLINIC_ROLES: { key: ClinicRoleKey; label: string; memberRole: Role; clinicalRole: ClinicalRole; text: string }[] = [
  { key: "Doctor", label: "Doctor", memberRole: "Staff", clinicalRole: "Doctor", text: "Consultations, diagnoses, prescriptions, tests, admissions and ward rounds." },
  { key: "Nurse", label: "Nurse or midwife", memberRole: "Staff", clinicalRole: "Nurse", text: "Vitals and triage, nursing notes, the fluid chart and doses; antenatal visits, deliveries and postnatal checks." },
  { key: "FrontDesk", label: "Front desk", memberRole: "Staff", clinicalRole: "FrontDesk", text: "Registration, appointments, check-in, the queue and beds. No clinical notes." },
  { key: "LabScientist", label: "Lab scientist", memberRole: "Staff", clinicalRole: "LabScientist", text: "The lab worklist, samples, labels and lab results. No clinical notes." },
  { key: "Pharmacist", label: "Pharmacist", memberRole: "Staff", clinicalRole: "Pharmacist", text: "Pharmacy stock, receipts, counts and dispensing. No clinical notes." },
  { key: "Cashier", label: "Cashier", memberRole: "Accountant", clinicalRole: "None", text: "Bills, deposits, payments, receipts and reports. No clinical notes." },
  { key: "Admin", label: "Admin", memberRole: "Admin", clinicalRole: "None", text: "Staff, settings, wards, prices and reports. Clinical notes only with a clinical role." },
];

/** Which clinic role a member holds now (Owner is not in the list: the medical director's role never changes). */
export function clinicRoleKey(memberRole: Role, clinicalRole: ClinicalRole): ClinicRoleKey | null {
  if (memberRole === "Admin") return "Admin";
  if (memberRole === "Accountant") return "Cashier";
  if (memberRole === "Staff") {
    if (clinicalRole === "Doctor") return "Doctor";
    if (clinicalRole === "Nurse") return "Nurse";
    if (clinicalRole === "FrontDesk") return "FrontDesk";
    if (clinicalRole === "LabScientist") return "LabScientist";
    if (clinicalRole === "Pharmacist") return "Pharmacist";
  }
  return null;
}

/** What the signed-in member may do in the UI. Every flag comes from the server's own answer at `GET /api/care/staff/me`. */
export interface CareAccess {
  memberRole: Role;
  clinicalRole: ClinicalRole;
  /** Owner. */
  isDirector: boolean;
  /** Owner or Admin: staff, setup, settings, waivers. */
  isLeadership: boolean;
  isCashier: boolean;
  /** Clinical notes, allergies, conditions, blood group, genotype. Never true in a support view. */
  isClinical: boolean;
  /** Doctor or Nurse without leadership: they don't see money items (price list, bills, reports). */
  isClinicalOnly: boolean;
  /** Registers patients and edits demographics: everyone but the cashier. */
  canRegister: boolean;
  /** Price list, and later bills and reports: everyone but clinical-only staff. */
  canSeeMoney: boolean;
  /** Writes the price list: leadership or the cashier. */
  canEditPrices: boolean;
  /** A platform admin's read-only support view: no writes at all. */
  readOnly: boolean;
  /** Wave 4: the lab worklist, samples and results (clinical staff and lab scientists). */
  canWorkLab: boolean;
  /** Wave 4: edits the lab catalogue (leadership and lab scientists). */
  canEditLabCatalogue: boolean;
  /** Wave 4: dispenses prescriptions (clinical staff and pharmacists). */
  canDispense: boolean;
  /** Wave 4: pharmacy stock, receipts, counts, alerts and reports (leadership and pharmacists; read-only in a support view). */
  canManageStock: boolean;
}

export function careAccess(me: CareMeDto, support: boolean): CareAccess {
  const isDirector = me.memberRole === "Owner";
  // The server's flags already account for the support view (never clinical); the extra && keeps the web strict either way.
  const isClinical = me.isClinical && !support;
  const isLeadership = me.isLeadership;
  const isCashier = me.isCashier;
  const clinicalStaff = me.clinicalRole === "Doctor" || me.clinicalRole === "Nurse";
  const isClinicalOnly = !isLeadership && !isCashier && clinicalStaff;
  return {
    memberRole: me.memberRole,
    clinicalRole: me.clinicalRole,
    isDirector,
    isLeadership,
    isCashier,
    isClinical,
    isClinicalOnly,
    canRegister: !isCashier && !support,
    canSeeMoney: !isClinicalOnly,
    canEditPrices: (isLeadership || isCashier) && !support,
    readOnly: support,
    canWorkLab: !!me.canWorkLab && !support,
    canEditLabCatalogue: !!me.canEditLabCatalogue && !support,
    canDispense: !!me.canDispense && !support,
    canManageStock: !!me.canManageStock,
  };
}

/**
 * Navigation needs: an item is shown only when the member's access has this flag. "director" is the medical director (Owner), a support
 * view of the director included where the API allows it (the unsigned-notes list is readable in support view, Task 16 ruling).
 */
export type NavNeed = "leadership" | "clinical" | "money" | "desk" | "director" | "cashier" | "doctor" | "lab" | "pharmacy" | "hmo" | "theatre";

/** Bills, payments and reports (Task 19): the cashier and leadership only. Front desk and clinical-only staff never get these screens. */
export function canTakeMoney(a: CareAccess): boolean {
  return a.isCashier || a.isLeadership;
}

/**
 * Post-build (user decision): doctors and the medical director review a test result before the patient's portal shows it. Never a nurse,
 * the front desk, the cashier, an admin without the doctor role, or the support view.
 */
export function canReviewResults(a: CareAccess): boolean {
  return !a.readOnly && a.isClinical && (a.isDirector || a.clinicalRole === "Doctor");
}

/** Front desk and leadership manage the patient's portal invites and links (Task 15 ruling); never the support view. */
export function canInvitePortal(a: CareAccess): boolean {
  return !a.readOnly && (a.isLeadership || (a.memberRole === "Staff" && a.clinicalRole === "FrontDesk"));
}

export function meets(a: CareAccess, need: NavNeed | undefined): boolean {
  switch (need) {
    case undefined:
      return true;
    case "leadership":
      return a.isLeadership;
    case "clinical":
      return a.isClinical;
    case "money":
      return a.canSeeMoney;
    case "desk":
      return !a.isCashier;
    case "director":
      return a.isDirector;
    case "cashier":
      return canTakeMoney(a);
    case "doctor":
      return a.isClinical && (a.isDirector || a.clinicalRole === "Doctor");
    case "lab":
      return a.canWorkLab || a.canEditLabCatalogue || a.isLeadership;
    case "pharmacy":
      return a.canDispense || a.canManageStock;
    case "hmo":
      return canHandleHmo(a) || (a.readOnly && a.isDirector);
    case "theatre":
      return canSeeTheatre(a) || canManageTheatres(a);
  }
}

/**
 * Wave 4 (the owner's role choice): HMO providers, bill splits, claims (with diagnosis codes) and HMO payments are the cashier's and the
 * medical director's. The support view reads only the HMO list and the debtors report.
 */
export function canHandleHmo(a: CareAccess): boolean {
  return !a.readOnly && (a.isDirector || a.isCashier);
}

/** Wave 4: a patient's HMO cover (member number): the front desk, the cashier and leadership; never the support view. */
export function canManageCover(a: CareAccess): boolean {
  return !a.readOnly && (a.isLeadership || a.isCashier || (a.memberRole === "Staff" && a.clinicalRole === "FrontDesk"));
}

/** Wave 4: maternity (the antenatal card, delivery, postnatal checks) is clinical: doctors, nurses and midwives, the director. */
export function canSeeMaternity(a: CareAccess): boolean {
  return a.isClinical;
}

/** Wave 4: theatre procedures, the checklist, operation notes and the day's list are clinical: doctors, nurses, the director. */
export function canSeeTheatre(a: CareAccess): boolean {
  return a.isClinical;
}

/** Wave 4: leadership sets up the theatres (rooms). */
export function canManageTheatres(a: CareAccess): boolean {
  return a.isLeadership && !a.readOnly;
}

/** Wave 4: the operation note is written by doctors (the procedure's surgeon) and the director. */
export function canWriteOperationNote(a: CareAccess): boolean {
  return !a.readOnly && a.isClinical && (a.isDirector || a.clinicalRole === "Doctor");
}

/** Wave 4: a video consultation is joined by the appointment's doctor or the director. */
export function canJoinVideo(a: CareAccess): boolean {
  return !a.readOnly && a.isClinical && (a.isDirector || a.clinicalRole === "Doctor");
}
