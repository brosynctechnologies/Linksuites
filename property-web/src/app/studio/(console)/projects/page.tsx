"use client";

import Link from "next/link";
import { asList } from "@/lib/api";
import { formatDay } from "@/lib/format";
import { formatMoney } from "@/lib/money";
import { useCan } from "@/lib/permissions";
import { useApi } from "@/lib/use-api";
import type { StudioProjectSummaryDto } from "@/lib/types";
import { BuildingIcon, ImageIcon, PlusIcon } from "@/components/icons";
import { ApiErrorView, EmptyState, PageHeader, PageLoader, StatusBadge, buttonClass } from "@/components/ui";
import { PROJECT_STATUS, STAGES } from "./editor";

export default function StudioProjectsPage() {
  const { data, error, reload } = useApi<StudioProjectSummaryDto[]>("/api/property/projects");
  const canEdit = useCan("listings.edit");
  const list = asList(data);
  const create = canEdit && (
    <Link href="/studio/projects/new" className={buttonClass("primary")}>
      <PlusIcon className="h-4 w-4" /> New project
    </Link>
  );

  return (
    <div className="space-y-4">
      <PageHeader
        title="Projects"
        subtitle="One page per estate: house types and prices, payment plans, phases, a progress gallery and your brochure. Leads arrive in Enquiries."
        action={create}
      />
      {!data && error && <ApiErrorView error={error} onRetry={reload} plan="Pro" />}
      {!data && !error && <PageLoader />}
      {data && list.length === 0 && (
        <EmptyState
          icon={<BuildingIcon />}
          title="No projects yet"
          text="Developers selling an estate can publish a project page on the Pro and Agency plans."
          action={create || undefined}
        />
      )}
      {list.length > 0 && (
        <ul className="divide-y divide-line-soft overflow-hidden rounded-panel border border-line bg-surface">
          {list.map((p) => {
            const st = PROJECT_STATUS[p.status] ?? { label: p.status, tone: "neutral" as const };
            return (
              <li key={p.id}>
                <Link href={`/studio/projects/${p.id}`} className="flex min-w-0 items-center gap-3 p-3 hover:bg-plaster-2/40 sm:p-4">
                  {p.coverUrl ? (
                    <img src={p.coverUrl} alt="" className="h-16 w-20 shrink-0 rounded-[4px] object-cover" />
                  ) : (
                    <span className="flex h-16 w-20 shrink-0 items-center justify-center rounded-[4px] bg-plaster-2 text-faint">
                      <ImageIcon className="h-5 w-5" />
                    </span>
                  )}
                  <span className="min-w-0 flex-1">
                    <span className="block truncate font-semibold text-asphalt">{p.name}</span>
                    <span className="block text-sm text-muted">
                      {p.areaName} · {STAGES.find((s) => s.value === p.stage)?.label ?? p.stage}
                      {p.fromPriceMinor != null && (
                        <>
                          {" "}
                          · from <span className="price text-asphalt">{formatMoney(p.fromPriceMinor, p.currency)}</span>
                        </>
                      )}
                    </span>
                    <span className="mt-1 flex flex-wrap items-center gap-2 text-xs text-muted">
                      <StatusBadge tone={st.tone}>{st.label}</StatusBadge>
                      {p.houseTypeCount} house type{p.houseTypeCount === 1 ? "" : "s"} · {p.listingCount} linked listing{p.listingCount === 1 ? "" : "s"} · updated{" "}
                      {formatDay(p.updatedAt)}
                    </span>
                  </span>
                </Link>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
