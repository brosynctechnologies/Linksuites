// Wave 4 multi-branch: the clinic group (docs/API.md "Branch groups", docs/CARE_API.md "Branches").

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

/** Lagos days; money in kobo; nothing clinical. */
export interface CareBranchFiguresDto {
  patientsSeenToday: number;
  patientsSeenThisMonth: number;
  admitted: number;
  admissionsThisMonth: number;
  takingsToday: number;
  takingsThisMonth: number;
  debtors: number;
  debtorsOwedMinor: number;
}

export interface BranchFiguresDto<T> {
  tenantId: string;
  name: string;
  head: boolean;
  figures: T;
}

export interface CareGroupDashboardDto {
  groupId: string;
  name: string;
  product: "care";
  date: string;
  hiddenBranches: number;
  totals: CareBranchFiguresDto;
  branches: BranchFiguresDto<CareBranchFiguresDto>[];
}
