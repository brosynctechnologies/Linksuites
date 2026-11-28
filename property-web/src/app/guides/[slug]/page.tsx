import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { Suspense } from "react";
import { formatDay } from "@/lib/format";
import { serverGet } from "@/lib/server-api";
import { shareMetadata } from "@/lib/site";
import { articleJsonLd } from "@/lib/structured-data";
import type { ArticleDto } from "@/lib/types";
import { GuideBody } from "@/components/guide-body";
import { LoadProblem, SitePage } from "@/components/site-chrome";
import { buttonClass, chipClass } from "@/components/styles";
import { JsonLd } from "@/components/suite/sections";

const guidePath = (slug: string) => `/api/guides/${encodeURIComponent(slug)}`;

export async function generateMetadata({ params }: PageProps<"/guides/[slug]">): Promise<Metadata> {
  const { slug } = await params;
  const res = await serverGet<ArticleDto>(guidePath(slug));
  // A real 404 must be decided here: metadata resolves before the page streams, so the response gets a 404 status.
  if (!res.ok && res.status === 404) notFound();
  if (!res.ok) return { title: "Guide" };
  const g = res.data;
  const url = `/guides/${g.slug}`;
  return {
    title: g.title,
    description: g.summary || undefined,
    alternates: { canonical: url },
    ...shareMetadata({ title: g.title, description: g.summary, url, image: g.coverUrl }),
  };
}

export default function GuidePage({ params }: PageProps<"/guides/[slug]">) {
  return (
    <SitePage>
      <Suspense fallback={<div className="mx-auto h-96 max-w-3xl animate-pulse px-4 py-10" aria-hidden="true" />}>
        {params.then((p) => (
          <Guide slug={p.slug} />
        ))}
      </Suspense>
    </SitePage>
  );
}

async function Guide({ slug }: { slug: string }) {
  const res = await serverGet<ArticleDto>(guidePath(slug));
  if (!res.ok && res.status === 404) notFound();
  if (!res.ok) {
    return (
      <div className="mx-auto max-w-3xl px-4 py-10 sm:px-6">
        <LoadProblem status={res.status} what="this guide" />
      </div>
    );
  }
  const g = res.data;
  return (
    <article className="mx-auto max-w-3xl px-4 py-8 sm:px-6">
      <JsonLd data={articleJsonLd(g)} />
      <nav aria-label="Breadcrumb">
        <ol className="flex items-center gap-1.5 text-sm text-muted">
          <li>
            <Link href="/guides" className="hover:text-asphalt hover:underline">
              Guides
            </Link>
          </li>
          <li aria-hidden="true">/</li>
          <li aria-current="page" className="truncate text-asphalt">
            {g.title}
          </li>
        </ol>
      </nav>
      <h1 className="display-wide mt-3 text-3xl font-bold text-asphalt sm:text-4xl">{g.title}</h1>
      {g.summary && <p className="mt-3 text-lg text-slate-700">{g.summary}</p>}
      <p className="mt-3 text-sm text-muted">
        {g.authorName ? `By ${g.authorName} · ` : ""}
        {g.publishedAt ? formatDay(g.publishedAt) : ""}
        {g.updatedAt && g.publishedAt && g.updatedAt.slice(0, 10) > g.publishedAt.slice(0, 10) ? ` · Updated ${formatDay(g.updatedAt)}` : ""}
      </p>
      {g.coverUrl && <img src={g.coverUrl} alt="" className="mt-6 aspect-[16/9] w-full rounded-panel bg-plaster-2 object-cover" />}
      <GuideBody blocks={g.blocks} />
      {(g.areas.length > 0 || g.tags.length > 0) && (
        <footer className="mt-10 space-y-3 border-t border-line pt-6">
          {g.areas.length > 0 && (
            <div className="flex flex-wrap gap-2">
              {g.areas.map((a) => (
                <Link key={a.slug} href={`/rent/${a.slug}`} className={buttonClass("secondary")}>
                  Homes in {a.name}
                </Link>
              ))}
            </div>
          )}
          {g.tags.length > 0 && (
            <div className="flex flex-wrap gap-1.5">
              {g.tags.map((t) => (
                <Link key={t} href={`/guides?tag=${encodeURIComponent(t)}`} className={chipClass(false)}>
                  {t.replace(/-/g, " ")}
                </Link>
              ))}
            </div>
          )}
        </footer>
      )}
    </article>
  );
}
