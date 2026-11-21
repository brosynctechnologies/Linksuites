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
