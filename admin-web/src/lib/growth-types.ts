/** Email campaigns and the report builder (docs/PLATFORM_API.md, Wave 4 admin console). */

export type CampaignStatus = "Draft" | "Scheduled" | "Sending" | "Sent" | "Cancelled";

export interface CampaignStats {
  recipients: number;
  waiting: number;
  queued: number;
  sent: number;
  failed: number;
  skipped: number;
  cancelled: number;
  unsubscribed: number;
}

export interface CampaignAudience {
  products: string[];
  planCodes: string[];
  activeWithinDays: number | null;
  allMembers: boolean;
}

export interface SaveCampaignRequest extends CampaignAudience {
  subject: string;
  body: string;
}

export interface CampaignDto extends SaveCampaignRequest {
  id: string;
  status: CampaignStatus;
  scheduledFor: string | null;
  startedAt: string | null;
  completedAt: string | null;
  createdAt: string;
  createdByName: string | null;
  stats: CampaignStats;
}

export interface ReportMeasure {
  key: string;
  label: string;
  money: boolean;
}

export type ReportPeriod = "day" | "week" | "month";

export interface ReportDefinition {
  measures: string[];
  products: string[];
  period: ReportPeriod;
  from: string;
  to: string;
  byProduct: boolean;
}

export interface ReportRow {
  period: string;
  start: string;
  product: string | null;
  values: Record<string, number>;
}

export interface ReportResult {
  definition: ReportDefinition;
  measures: ReportMeasure[];
  rows: ReportRow[];
  totals: Record<string, number>;
}

export interface SavedReport {
  id: string;
  name: string;
  definition: ReportDefinition;
  createdAt: string;
  createdByName: string | null;
}

export interface ReportsHome {
  measures: ReportMeasure[];
  saved: SavedReport[];
}
