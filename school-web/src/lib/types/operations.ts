// School operations types: library, transport, hostel and payroll.
// Mirrors api/src/Saas.Application/School/{LibraryService,TransportService,HostelService,PayrollService}.cs. Money is in kobo;
// dates are yyyy-mm-dd; enums travel as strings.

// ---- Library ----

export type LibraryBorrowerKind = "Student" | "Staff";

export interface LibraryBookDto {
  id: string;
  title: string;
  author: string | null;
  isbn: string | null;
  category: string | null;
  copies: number;
  available: number;
  onLoan: number;
}
export interface LibraryCopyDto {
  id: string;
  accessionNo: string | null;
  withdrawn: boolean;
  loanId: string | null;
  borrower: string | null;
  dueOn: string | null;
}
export interface LibraryBookDetailDto {
  id: string;
  title: string;
  author: string | null;
  isbn: string | null;
  category: string | null;
  copies: LibraryCopyDto[];
}
export interface LibraryLoanDto {
  id: string;
  copyId: string;
  bookId: string;
  title: string;
  accessionNo: string | null;
  borrowerKind: LibraryBorrowerKind;
  studentId: string | null;
  staffId: string | null;
  borrower: string;
  className: string | null;
  loanedOn: string;
  dueOn: string;
  returnedOn: string | null;
  daysOverdue: number;
  fineMinor: number | null;
  fineNote: string | null;
  reminders: number;
}
export interface LibraryBorrowerDto {
  kind: LibraryBorrowerKind;
  id: string;
  name: string;
  detail: string;
}
export interface ChildLibraryLoanDto {
  title: string;
  author: string | null;
  loanedOn: string;
  dueOn: string;
  returnedOn: string | null;
  daysOverdue: number;
  fineMinor: number | null;
  fineNote: string | null;
}

// ---- Transport ----

export interface SchoolBusDto {
  id: string;
  name: string;
  plateNo: string | null;
  capacity: number;
  driverName: string | null;
  driverPhone: string | null;
}
export interface TransportStopDto {
  id: string;
  name: string;
  order: number;
  pickupTime: string | null;
  dropOffTime: string | null;
  students: number;
}
export interface TransportRouteDto {
  id: string;
  name: string;
  description: string | null;
  feeMinor: number;
  busId: string | null;
  busName: string | null;
  capacity: number | null;
  termId: string;
  assigned: number;
  stops: TransportStopDto[];
}
export interface TransportAssignmentDto {
  studentId: string;
  studentName: string;
  admissionNo: string;
  className: string | null;
  termId: string;
  routeId: string;
  routeName: string;
  stopId: string;
  stopName: string;
}
/** `GET /api/parent/children/{id}/transport`: null when the child doesn't use school transport this term. */
export interface ChildTransportDto {
  termName: string;
  route: string;
  stop: string;
  pickupTime: string | null;
  dropOffTime: string | null;
  bus: string | null;
  plateNo: string | null;
  driverName: string | null;
  driverPhone: string | null;
  feeMinor: number;
}

// ---- Hostel ----

export interface HostelDto {
  id: string;
  name: string;
  gender: string | null;
  feeMinor: number;
  termId: string;
  rooms: number;
  beds: number;
  occupied: number;
}
export interface HostelBedDto {
  id: string;
  label: string;
  studentId: string | null;
  studentName: string | null;
  className: string | null;
}
export interface HostelRoomDto {
  id: string;
  name: string;
  beds: HostelBedDto[];
}
export interface HostelDetailDto {
  id: string;
  name: string;
  gender: string | null;
  feeMinor: number;
  termId: string;
  rooms: HostelRoomDto[];
}
export type ExeatStatus = "Pending" | "Approved" | "Declined" | "Cancelled";
export interface ExeatDto {
  id: string;
  studentId: string;
  studentName: string;
  className: string | null;
  hostel: string | null;
  leaveAt: string;
  returnAt: string;
  reason: string;
  status: ExeatStatus;
  requestedBy: string;
  byParent: boolean;
  decidedBy: string | null;
  decidedAt: string | null;
  decisionNote: string | null;
  createdAt: string;
}
export interface BoarderOptionDto {
  studentId: string;
  name: string;
  detail: string;
}
/** `GET /api/parent/children/{id}/hostel`: the bed this term (null for a day student) and the exeat requests. */
export interface ChildHostelDto {
  termName: string | null;
  hostel: string | null;
  room: string | null;
  bed: string | null;
  feeMinor: number | null;
  exeats: ExeatDto[];
}

// ---- Payroll ----

export interface PayLineDto {
  name: string;
  amountMinor: number;
}
export interface StaffSalaryDto {
  staffId: string;
  name: string;
  jobTitle: string;
  staffNo: string | null;
  hasSalary: boolean;
  basicMinor: number;
  allowances: PayLineDto[];
  deductions: PayLineDto[];
  grossMinor: number;
  netMinor: number;
  bankName: string | null;
  accountNumber: string | null;
  accountName: string | null;
}
export type PayrollRunStatus = "Draft" | "Finalised";
export interface PayslipDto {
  id: string;
  runId: string;
  year: number;
  month: number;
  label: string;
  status: PayrollRunStatus;
  staffId: string;
  name: string;
  jobTitle: string;
  staffNo: string | null;
  basicMinor: number;
  allowances: PayLineDto[];
  deductions: PayLineDto[];
  grossMinor: number;
  deductionsMinor: number;
  netMinor: number;
  bankName: string | null;
  accountNumber: string | null;
  accountName: string | null;
}
export interface PayrollRunDto {
  id: string;
  year: number;
  month: number;
  label: string;
  status: PayrollRunStatus;
  staff: number;
  grossMinor: number;
  deductionsMinor: number;
  netMinor: number;
  finalisedAt: string | null;
}
export interface PayrollRunDetailDto extends PayrollRunDto {
  payslips: PayslipDto[];
}
