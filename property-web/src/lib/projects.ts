import type { ProjectStage } from "./types";

/** How a project's build stage reads on public pages. */
export const STAGE: Record<ProjectStage, string> = {
  OffPlan: "Off-plan",
  UnderConstruction: "Under construction",
  Completed: "Completed",
  SoldOut: "Sold out",
};
