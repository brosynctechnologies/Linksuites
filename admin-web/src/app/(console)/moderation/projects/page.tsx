"use client";

import { useState } from "react";
import { RequireArea } from "@/components/console";
import { ExternalIcon } from "@/components/icons";
import { Dialog, PageHeader, StatusBadge } from "@/components/ui";
import { Queue } from "@/components/queue";
import { api } from "@/lib/api";
import { money, stamp } from "@/lib/format";
import type { ProjectModerationItemDto } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const STAGE: Record<string, string> = {
  OffPlan: "Off-plan",
  UnderConstruction: "Under construction",
  Completed: "Completed",
  SoldOut: "Sold out",
};

export default function ProjectsQueuePage() {
  return (
    <RequireArea area="moderation">
      <ProjectsQueue />
    </RequireArea>
  );
}

function ProjectsQueue() {
  const { data, error, reload, setData } = useApi<ProjectModerationItemDto[]>("/api/admin/property/projects");

  return (
    <>
      <PageHeader
        title="Projects"
        subtitle="Developer project pages from unverified agencies, and hidden ones. Approving publishes the page; rejecting sends your note to the developer."
      />
      <Queue
        items={data}
        error={error}
        reload={reload}
        config={{
          label: "Projects queue",
          getId: (p) => p.projectId,
          getTitle: (p) => p.name,
          approveLabel: "Approve",
          rejectLabel: "Reject",
          rejectNote: { label: "Note to the developer", prompt: (p) => `Tell ${p.agencyName} what to fix in "${p.name}". They see this note in the studio.`, required: true },
          decide: async (p, approve, note) => {
            await api(`/api/admin/property/projects/${p.projectId}/decision`, { method: "POST", body: { approve, note } });
            setData((xs) => (xs ?? []).filter((x) => x.projectId !== p.projectId));
            return approve ? "Project approved" : "Project rejected";
          },
          emptyTitle: "The projects queue is clear",
          emptyText: "Project pages from unverified developers appear here.",
          renderRow: (p) => (
            <>
              <span className="flex items-center gap-2">
                <StatusBadge status={p.status} />
              </span>
              <span className="mt-1 block truncate font-medium">{p.name}</span>
              <span className="block truncate text-xs text-muted">
                {p.agencyName} · {stamp(p.submittedAt)}
              </span>
            </>
          ),
          renderDetail: (p) => <ProjectDetail p={p} />,
        }}
      />
    </>
  );
}

function ProjectDetail({ p }: { p: ProjectModerationItemDto }) {
  const [open, setOpen] = useState<number | null>(null);
  const photos = p.photos ?? [];
  return (
    <div className="space-y-4">
      <div className="grid gap-4 xl:grid-cols-[minmax(0,3fr)_minmax(0,2fr)]">
        <div className="min-w-0 space-y-2">
          {photos.length > 0 ? (
            <button type="button" onClick={() => setOpen(0)} className="block w-full rounded-control" aria-label={`Open photo 1 of ${photos.length} of ${p.name}`}>
              <img src={photos[0]} alt="" className="aspect-[4/3] w-full rounded-control bg-concrete object-cover" />
            </button>
          ) : (
            <div className="flex aspect-[4/3] w-full items-center justify-center rounded-control bg-concrete text-sm text-muted">No progress photos</div>
          )}
          {photos.length > 1 && (
            <ul className="grid grid-cols-5 gap-1.5 sm:grid-cols-6" aria-label={`${photos.length} photos`}>
              {photos.map((src, i) => (
                <li key={`${i}-${src}`}>
                  <button type="button" onClick={() => setOpen(i)} className="block w-full rounded-control" aria-label={`Open photo ${i + 1} of ${photos.length}`}>
                    <img src={src} alt="" loading="lazy" className="aspect-square w-full rounded-control bg-concrete object-cover hover:opacity-85" />
                  </button>
                </li>
              ))}
            </ul>
          )}
        </div>
        <div className="min-w-0 space-y-2 text-sm">
          <h2 className="text-lg font-semibold">{p.name}</h2>
          {p.fromPriceMinor !== null && (
            <p className="tnum text-base font-semibold">
              <span className="font-normal text-muted">From </span>
              {money(p.fromPriceMinor, p.currency)}
            </p>
          )}
          <p className="text-muted">{p.areaName || "—"}</p>
          <dl className="grid grid-cols-[max-content_1fr] gap-x-4 gap-y-1.5 border-t border-line-soft pt-2">
            <dt className="text-muted">Developer</dt>
            <dd>
              {p.agencyName} <span className="font-mono text-xs text-muted">{p.agencySlug}</span>
            </dd>
            <dt className="text-muted">Verified</dt>
            <dd>{p.agencyVerified ? <StatusBadge tone="ok">Verified</StatusBadge> : <StatusBadge tone="wait">Not verified</StatusBadge>}</dd>
            <dt className="text-muted">Stage</dt>
            <dd>{STAGE[p.stage] ?? p.stage}</dd>
            <dt className="text-muted">House types</dt>
            <dd className="tnum">{p.houseTypeCount}</dd>
            <dt className="text-muted">Brochure</dt>
            <dd>
              {p.brochureUrl ? (
                <a href={p.brochureUrl} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 underline underline-offset-2">
                  Open PDF <ExternalIcon className="h-4 w-4" />
                </a>
              ) : (
                "—"
              )}
            </dd>
            <dt className="text-muted">{p.status === "Hidden" ? "Hidden" : "Submitted"}</dt>
            <dd>{stamp(p.submittedAt)}</dd>
            <dt className="text-muted">Project id</dt>
            <dd className="font-mono text-xs break-all">{p.projectId}</dd>
          </dl>
          {p.note && <p className="rounded-control bg-concrete-2 px-3 py-2">Note: {p.note}</p>}
          {p.publicUrl && (
            <div className="pt-1">
              <a
                href={p.publicUrl}
                target="_blank"
                rel="noopener noreferrer"
                className="inline-flex min-h-10 items-center gap-1.5 rounded-control border border-line px-3 text-sm font-medium hover:bg-concrete-2"
              >
                View public page <ExternalIcon className="h-4 w-4" />
              </a>
              <p className="mt-1 text-xs text-muted">Only works once the project is live.</p>
            </div>
          )}
        </div>
      </div>
      {p.description && (
        <section className="border-t border-line pt-4">
          <h3 className="text-sm font-semibold">Description</h3>
          <p className="mt-1 text-sm whitespace-pre-line">{p.description}</p>
        </section>
      )}
      <Dialog open={open !== null && photos.length > 0} onClose={() => setOpen(null)} title={open === null ? p.name : `Photo ${open + 1} of ${photos.length}`} wide>
        {open !== null && photos[open] && (
          <img src={photos[open]} alt={`Photo ${open + 1} of ${p.name}`} className="mx-auto max-h-[70dvh] w-auto max-w-full rounded-control bg-concrete object-contain" />
        )}
      </Dialog>
    </div>
  );
}
