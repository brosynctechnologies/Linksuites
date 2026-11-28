// Wave 4, CareLink module 4c items 5 and 6: theatre scheduling (clinical) and telemedicine (Daily video consultations).

import type { BadgeTone } from "@/components/ui";

export type ProcedureStatus = "Booked" | "InProgress" | "Done" | "Cancelled";
export type ChecklistPhase = "SignIn" | "TimeOut" | "SignOut";
export type NoteStatus = "Draft" | "Signed";

export const PROCEDURE_STATUS: Record<ProcedureStatus, { label: string; tone: BadgeTone }> = {
  Booked: { label: "Booked", tone: "scrub" },
  InProgress: { label: "In theatre", tone: "iodine" },
  Done: { label: "Done", tone: "pass" },
  Cancelled: { label: "Cancelled", tone: "neutral" },
};

export interface TheatreRoomDto {
  id: string;
  name: string;
  active: boolean;
}

export interface TeamMemberDto {
  userId: string;
  name: string;
}

export interface TheatreStaffDto {
  userId: string;
  name: string;
  clinicalRole: "Doctor" | "Nurse";
}

export interface ProcedureChargeDto {
  priceItemId: string;
  name: string;
  priceMinor: number;
}

export interface ChecklistItemDto {
  key: string;
  label: string;
  tickedByName: string | null;
  tickedAt: string | null;
}

export interface ChecklistPhaseDto {
  phase: ChecklistPhase;
  label: string;
  complete: boolean;
  items: ChecklistItemDto[];
}

export interface OperationNoteDto {
  surgeonUserId: string;
  surgeonName: string;
  findings: string | null;
  procedureDone: string | null;
  complications: string | null;
  bloodLossMl: number | null;
  postOpInstructions: string | null;
  status: NoteStatus;
  writtenByName: string;
  writtenAt: string;
  signedAt: string | null;
}

export interface ProcedureDto {
  id: string;
  patientId: string;
  patientNumber: string;
  patientName: string;
  roomId: string;
  roomName: string;
  procedureName: string;
  start: string;
  end: string;
  status: ProcedureStatus;
  surgeon: TeamMemberDto;
  anaesthetist: TeamMemberDto | null;
  scrubNurse: TeamMemberDto | null;
  assistants: TeamMemberDto[];
  admissionId: string | null;
  visitId: string | null;
  charges: ProcedureChargeDto[];
  bookedByName: string;
  bookedAt: string;
  cancelReason: string | null;
  completedAt: string | null;
  billId: string | null;
  checklist: ChecklistPhaseDto[];
  operationNote: OperationNoteDto | null;
  /** Only on the completion's answer: price items off the active list then, so not charged. */
  skippedCharges?: ProcedureChargeDto[] | null;
}

export interface ProcedureListItemDto {
  id: string;
  patientId: string;
  patientNumber: string;
  patientName: string;
  roomId: string;
  roomName: string;
  procedureName: string;
  start: string;
  end: string;
  status: ProcedureStatus;
  surgeonName: string;
  anaesthetistName: string | null;
  scrubNurseName: string | null;
  assistantNames: string[];
  checklistTicked: number;
  checklistTotal: number;
}

export interface TheatreListDto {
  date: string;
  rooms: TheatreRoomDto[];
  procedures: ProcedureListItemDto[];
}

// ---- Telemedicine ----

export interface VideoSettingsDto {
  enabled: boolean;
  opensMinutesBefore: number;
}

/** A join: the room URL and a meeting token for Daily Prebuilt; joinUrl opens it in a new tab. */
export interface VideoJoinDto {
  appointmentId: string;
  roomUrl: string;
  token: string;
  joinUrl: string;
  expiresAt: string;
  visitId: string | null;
}
