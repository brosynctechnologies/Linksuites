import type { Metadata } from "next";
import Link from "next/link";
import { Suspense } from "react";
import { plural, projectPath } from "@/lib/format";
import { formatMoney } from "@/lib/money";
import { first, query, serverGet } from "@/lib/server-api";
import { shareMetadata } from "@/lib/site";
import type { Paged, ProjectCardDto } from "@/lib/types";
import { VerifiedSeal } from "@/components/badges";
import { LoadProblem, SitePage } from "@/components/site-chrome";
import { linkClass } from "@/components/styles";
import { STAGE } from "@/lib/projects";

const PAGE_SIZE = 24;
const description = "New estates and off-plan homes from Nigerian developers: house types, prices, payment plans and building progress.";

export const metadata: Metadata = {
  title: "New developments and off-plan estates",
  description,
  alternates: { canonical: "/projects" },
  ...shareMetadata({ title: "New developments and off-plan estates", description, url: "/projects" }),
};

export default function ProjectsPage({ searchParams }: PageProps<"/projects">) {
  return (
    <SitePage>
      <div className="mx-auto max-w-6xl px-4 py-8 sm:px-6">
        <h1 className="display-wide text-2xl font-bold text-asphalt sm:text-3xl">New developments</h1>
        <p className="mt-2 max-w-2xl text-slate-600">{description}</p>
        <Suspense fallback={<div className="mt-6 h-64 animate-pulse rounded-panel bg-plaster-2" aria-hidden="true" />}>
          {searchParams.then((sp) => (
            <Projects location={first(sp.location)} page={Math.max(1, Number(first(sp.page)) || 1)} />
          ))}
        </Suspense>
      </div>
    </SitePage>
  );
}

async function Projects({ location, page }: { location?: string; page: number }) {
  const res = await serverGet<Paged<ProjectCardDto>>(`/api/projects${query({ location, page, pageSize: PAGE_SIZE })}`);
  if (!res.ok) return <LoadProblem status={res.status} what="projects" />;
  const { items, total } = res.data;
  if (items.length === 0) return <p className="mt-8 text-slate-600">No projects here yet. Check back soon.</p>;
  const pages = Math.ceil(total / PAGE_SIZE);
  const href = (n: number) => `/projects${query({ location, page: n > 1 ? n : undefined })}`;
  return (
    <>
      <p className="mt-6 text-sm text-muted">{plural(total, "project")}</p>
      <ul className="mt-3 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        {items.map((p) => (
          <li key={p.id} className="overflow-hidden rounded-panel border border-line bg-surface">
            <Link href={projectPath(p.agencySlug, p.slug)} className="block">
              {p.coverUrl ? (
                <img src={p.coverUrl} alt="" loading="lazy" className="aspect-[4/3] w-full bg-plaster-2 object-cover" />
              ) : (
                <div className="aspect-[4/3] w-full bg-plaster-2" />
              )}
              <div className="space-y-1 p-4">
                <p className="text-xs font-semibold text-adire">{STAGE[p.stage]}</p>
                <h2 className="font-semibold text-asphalt">{p.name}</h2>
                <p className="text-sm text-slate-600">{[p.areaName, p.cityName].filter(Boolean).join(", ")}</p>
                {p.fromPriceMinor !== null && <p className="price text-adire">From {formatMoney(p.fromPriceMinor, p.currency)}</p>}
                <p className="flex items-center gap-1.5 text-xs text-muted">
                  {p.agencyName} <VerifiedSeal verified={p.verified} />
                </p>
              </div>
            </Link>
          </li>
        ))}
      </ul>
      {pages > 1 && (
        <nav aria-label="Pages" className="mt-6 flex justify-between">
          {page > 1 ? <Link href={href(page - 1)} className={linkClass}>Previous</Link> : <span />}
          {page < pages ? <Link href={href(page + 1)} className={linkClass}>Next</Link> : <span />}
        </nav>
      )}
    </>
  );
}
