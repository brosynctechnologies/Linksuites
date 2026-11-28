// Wave 4 multi-branch: the proprietor's group of campuses (docs/API.md "Branch groups", docs/SCHOOL_API.md "Branches").

export interface MyBusinessDto {
  tenantId: string;
  name: string;
  role: string;
  current: boolean;
}

export interface GroupBranchDto {
  tenantId: string;
  name: string;
  slug: string;
  head: boolean;
  current: boolean;
  status: "Active" | "Suspended" | "Closed";
}

export interface GroupDto {
  id: string;
  name: string;
  product: string;
  headTenantId: string;
  canManage: boolean;
  /** The head office's plan: how many branches the group may have, head office included (0 = none, -1 = unlimited). */
  branchLimit: number;
  branches: GroupBranchDto[];
}

export interface SchoolBranchFiguresDto {
  students: number;
  staff: number;
  classes: number;
  registersTaken: number;
  present: number;
  absent: number;
  late: number;
  excused: number;
  attendancePercent: number | null;
  term: string | null;
  feesBilled: number;
  feesCollected: number;
  feesOutstanding: number;
}

export interface BranchFiguresDto<T> {
  tenantId: string;
  name: string;
  head: boolean;
  figures: T;
}

export interface SchoolGroupDashboardDto {
  groupId: string;
  name: string;
  product: "school";
  date: string;
  hiddenBranches: number;
  totals: SchoolBranchFiguresDto;
  branches: BranchFiguresDto<SchoolBranchFiguresDto>[];
}
