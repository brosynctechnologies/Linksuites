import type { Metadata } from "next";
import Link from "next/link";
import { Suspense } from "react";
import { formatDay } from "@/lib/format";
import { first, query, serverGet } from "@/lib/server-api";
import { shareMetadata } from "@/lib/site";
import type { ArticleCardDto, Paged } from "@/lib/types";
import { LoadProblem, SitePage } from "@/components/site-chrome";
import { chipClass, linkClass } from "@/components/styles";

const PAGE_SIZE = 12;
const description = "Area guides and renting tips: what homes cost, what to check before you pay, and how to move without stress.";

export const metadata: Metadata = {
  title: "Area guides and renting tips",
  description,
  alternates: { canonical: "/guides" },
  ...shareMetadata({ title: "Area guides and renting tips", description, url: "/guides" }),
};

export default function GuidesPage({ searchParams }: PageProps<"/guides">) {
  return (
    <SitePage>
      <div className="mx-auto max-w-6xl px-4 py-8 sm:px-6">
        <h1 className="display-wide text-2xl font-bold text-asphalt sm:text-3xl">Guides</h1>
        <p className="mt-2 max-w-2xl text-slate-600">{description}</p>
        <Suspense fallback={<div className="mt-6 h-64 animate-pulse rounded-panel bg-plaster-2" aria-hidden="true" />}>
          {searchParams.then((sp) => (
            <Guides tag={first(sp.tag)} area={first(sp.area)} page={Math.max(1, Number(first(sp.page)) || 1)} />
          ))}
        </Suspense>
      </div>
    </SitePage>
  );
}

async function Guides({ tag, area, page }: { tag?: string; area?: string; page: number }) {
  const res = await serverGet<Paged<ArticleCardDto>>(`/api/guides${query({ tag, area, page, pageSize: PAGE_SIZE })}`);
  if (!res.ok) return <LoadProblem status={res.status} what="guides" />;
  const { items, total } = res.data;
  const pages = Math.ceil(total / PAGE_SIZE);
  const href = (n: number) => `/guides${query({ tag, area, page: n > 1 ? n : undefined })}`;
  return (
    <>
      {(tag || area) && (
        <p className="mt-4 text-sm text-slate-700">
          Showing guides {tag ? `tagged “${tag.replace(/-/g, " ")}”` : `about ${area?.replace(/-/g, " ")}`}.{" "}
          <Link href="/guides" className={linkClass}>
            All guides
          </Link>
        </p>
      )}
      {items.length === 0 ? (
        <p className="mt-8 text-slate-600">No guides here yet. Check back soon.</p>
      ) : (
        <ul className="mt-6 grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
          {items.map((g) => (
            <li key={g.id} className="overflow-hidden rounded-panel border border-line bg-surface">
              <Link href={`/guides/${g.slug}`} className="block">
                {g.coverUrl ? (
                  <img src={g.coverUrl} alt="" loading="lazy" className="aspect-[16/9] w-full bg-plaster-2 object-cover" />
                ) : (
                  <div className="aspect-[16/9] w-full bg-adire-wash" />
                )}
                <div className="space-y-1 p-4">
                  <h2 className="font-semibold text-asphalt">{g.title}</h2>
                  {g.summary && <p className="line-clamp-3 text-sm text-slate-600">{g.summary}</p>}
                  {g.publishedAt && <p className="text-xs text-muted">{formatDay(g.publishedAt)}</p>}
                </div>
              </Link>
              {g.tags.length > 0 && (
                <div className="flex flex-wrap gap-1.5 px-4 pb-4">
                  {g.tags.map((t) => (
                    <Link key={t} href={`/guides?tag=${encodeURIComponent(t)}`} className={chipClass(false)}>
                      {t.replace(/-/g, " ")}
                    </Link>
                  ))}
                </div>
              )}
            </li>
          ))}
        </ul>
      )}
      {pages > 1 && (
        <nav aria-label="Pages" className="mt-6 flex justify-between">
          {page > 1 ? (
            <Link href={href(page - 1)} className={linkClass}>
              Previous
            </Link>
          ) : (
            <span />
          )}
          {page < pages ? (
            <Link href={href(page + 1)} className={linkClass}>
              Next
            </Link>
          ) : (
            <span />
          )}
        </nav>
      )}
    </>
  );
}
