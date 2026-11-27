import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { Suspense } from "react";
import { placeLine, plural, projectPath } from "@/lib/format";
import { formatMoney } from "@/lib/money";
import { serverGet } from "@/lib/server-api";
import { shareMetadata } from "@/lib/site";
import { projectJsonLd } from "@/lib/structured-data";
import { STAGE } from "@/lib/projects";
import type { PhaseStatus, ProjectDetailDto } from "@/lib/types";
import { VerifiedSeal } from "@/components/badges";
import { FileIcon } from "@/components/icons";
import { ListingGrid } from "@/components/listing-card";
import { PointMap } from "@/components/maps";
import { LoadProblem, SitePage } from "@/components/site-chrome";
import { linkClass } from "@/components/styles";
import { JsonLd } from "@/components/suite/sections";
import { ContactButtons, EnquiryForm } from "../../../listings/[agency]/[slug]/contact";
import { Gallery } from "../../../listings/[agency]/[slug]/gallery";

const PHASE: Record<PhaseStatus, string> = { Planned: "Planned", UnderConstruction: "Under construction", Completed: "Completed" };

function detailPath(agency: string, slug: string) {
  return `/api/projects/${encodeURIComponent(agency)}/${encodeURIComponent(slug)}`;
}

export async function generateMetadata({ params }: PageProps<"/projects/[agency]/[slug]">): Promise<Metadata> {
  const { agency, slug } = await params;
  const res = await serverGet<ProjectDetailDto>(detailPath(agency, slug));
  // A real 404 must be decided here: metadata resolves before the page streams, so the response gets a 404 status.
  if (!res.ok && res.status === 404) notFound();
  if (!res.ok) return { title: "Project" };
  const p = res.data;
  const place = placeLine(...p.breadcrumb.slice(-2).reverse().map((b) => b.name));
  const from = p.fromPriceMinor ? ` From ${formatMoney(p.fromPriceMinor, p.currency)}.` : "";
  const plans = p.paymentPlans.length ? ` ${plural(p.paymentPlans.length, "payment plan")}.` : "";
  const description = `${STAGE[p.stage]} estate in ${place} by ${p.agency.name}.${from}${plans} House types, prices and progress photos.`;
  const url = projectPath(p.agency.slug, p.slug);
  return {
    title: `${p.name}, ${place}`,
    description,
    alternates: { canonical: url },
    ...shareMetadata({ title: p.name, description, url, image: p.photos[0]?.cardUrl }),
  };
}

export default function ProjectPage({ params }: PageProps<"/projects/[agency]/[slug]">) {
  return (
    <SitePage>
      <Suspense fallback={<div className="mx-auto aspect-[16/9] max-w-6xl animate-pulse bg-plaster-2 sm:mt-6 sm:rounded-panel" aria-hidden="true" />}>
        {params.then((p) => (
          <Project agency={p.agency} slug={p.slug} />
        ))}
      </Suspense>
    </SitePage>
  );
}

async function Project({ agency, slug }: { agency: string; slug: string }) {
  const res = await serverGet<ProjectDetailDto>(detailPath(agency, slug));
  if (!res.ok && res.status === 404) notFound();
  if (!res.ok) {
    return (
      <div className="mx-auto max-w-6xl px-4 py-10 sm:px-6">
        <LoadProblem status={res.status} what="this project" />
      </div>
    );
  }
  const p = res.data;
  const path = projectPath(p.agency.slug, p.slug);
  const place = placeLine(...[...p.breadcrumb].reverse().slice(0, 2).map((b) => b.name));
  const contact = { id: p.id, title: p.name, path, purpose: "Sale" };

  return (
    <article className="pb-12">
      <JsonLd data={projectJsonLd(p)} />
      <nav aria-label="Breadcrumb" className="mx-auto max-w-6xl px-4 pt-4 sm:px-6">
        <ol className="flex items-center gap-1.5 text-sm text-muted">
          <li>
            <Link href="/projects" className="hover:text-asphalt hover:underline">
              Projects
            </Link>
          </li>
          <li aria-hidden="true">/</li>
          <li className="truncate">{p.name}</li>
        </ol>
      </nav>

      {p.photos.length > 0 && (
        <div className="mx-auto mt-3 max-w-6xl sm:px-6">
          {/* Only processed (Ready) photos are public, so every size is there. */}
          <Gallery
            photos={p.photos.flatMap((ph) => (ph.thumbUrl && ph.cardUrl && ph.fullUrl ? [{ ...ph, thumbUrl: ph.thumbUrl, cardUrl: ph.cardUrl, fullUrl: ph.fullUrl }] : []))}
            title={p.name}
          />
        </div>
      )}

      <div className="mx-auto mt-5 grid max-w-6xl gap-8 px-4 sm:px-6 lg:grid-cols-[minmax(0,1fr)_23rem] lg:gap-10">
        <div className="min-w-0 space-y-8">
          <header>
            <p className="text-sm font-semibold text-adire">{STAGE[p.stage]}</p>
            <h1 className="mt-1 text-2xl font-semibold text-asphalt sm:text-3xl">{p.name}</h1>
            <p className="mt-1 text-slate-600">{p.address ? `${p.address}, ${place}` : place}</p>
            {p.fromPriceMinor !== null && (
              <p className="mt-2 text-adire">
                <span className="text-lg font-semibold text-muted">From </span>
                <span className="price text-[1.75rem] leading-tight">{formatMoney(p.fromPriceMinor, p.currency)}</span>
              </p>
            )}
            <p className="mt-3 flex flex-wrap items-center gap-x-2 gap-y-1 text-sm text-slate-600">
              By{" "}
              <Link href={`/agencies/${p.agency.slug}`} className="font-semibold text-asphalt hover:underline">
                {p.agency.name}
              </Link>
              <VerifiedSeal verified={p.agency.verified} />
            </p>
          </header>

          {p.description && (
            <section aria-labelledby="about-h">
              <h2 id="about-h" className="text-lg font-semibold text-asphalt">
                About the estate
              </h2>
              <p className="prose-listing mt-2">{p.description}</p>
            </section>
          )}

          {p.houseTypes.length > 0 && (
            <section aria-labelledby="types-h">
              <h2 id="types-h" className="text-lg font-semibold text-asphalt">
                House types and prices
              </h2>
              <div className="mt-3 overflow-x-auto rounded-panel border border-line">
                <table className="w-full min-w-[32rem] text-sm">
                  <thead className="bg-plaster-2 text-left text-muted">
                    <tr>
                      <th scope="col" className="px-3 py-2 font-medium">House type</th>
                      <th scope="col" className="px-3 py-2 font-medium">Bedrooms</th>
                      <th scope="col" className="px-3 py-2 font-medium">Size</th>
                      <th scope="col" className="px-3 py-2 text-right font-medium">Price</th>
                    </tr>
                  </thead>
                  <tbody>
                    {p.houseTypes.map((h, i) => (
                      <tr key={i} className="border-t border-line">
                        <th scope="row" className="px-3 py-2 text-left font-semibold text-asphalt">
                          {h.name}
                          {h.unitsAvailable !== null && (
                            <span className="block text-xs font-normal text-muted">{h.unitsAvailable === 0 ? "Sold out" : `${plural(h.unitsAvailable, "unit")} left`}</span>
                          )}
                        </th>
                        <td className="px-3 py-2">{h.bedrooms}</td>
                        <td className="px-3 py-2">{h.sizeSqm ? `${h.sizeSqm} m²` : "—"}</td>
                        <td className="price px-3 py-2 text-right">{formatMoney(h.priceMinor, p.currency)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </section>
          )}

          {p.paymentPlans.length > 0 && (
            <section aria-labelledby="plans-h">
              <h2 id="plans-h" className="text-lg font-semibold text-asphalt">
                Payment plans
              </h2>
              <ul className="mt-3 grid gap-3 sm:grid-cols-2">
                {p.paymentPlans.map((plan, i) => (
                  <li key={i} className="rounded-panel border border-line bg-surface p-4">
                    <p className="font-semibold text-asphalt">{plan.name}</p>
                    <p className="mt-1 text-sm text-slate-700">
                      {plan.months === 0 ? "Pay in full" : `${plan.depositPercent}% deposit, then the balance over ${plural(plan.months, "month")}`}
                    </p>
                    {plan.note && <p className="mt-1 text-xs text-muted">{plan.note}</p>}
                  </li>
                ))}
              </ul>
            </section>
          )}

          {p.phases.length > 0 && (
            <section aria-labelledby="phases-h">
              <h2 id="phases-h" className="text-lg font-semibold text-asphalt">
                Phases
              </h2>
              <ol className="mt-3 space-y-3 border-l-2 border-line pl-4">
                {p.phases.map((ph, i) => (
                  <li key={i}>
                    <p className="font-semibold text-asphalt">
                      {ph.name} <span className="text-sm font-normal text-muted">· {PHASE[ph.status]}{ph.completion ? `, ${ph.completion}` : ""}</span>
                    </p>
                    {ph.description && <p className="text-sm text-slate-700">{ph.description}</p>}
                  </li>
                ))}
              </ol>
            </section>
          )}

          {p.lat !== null && p.lng !== null && (
            <section aria-labelledby="map-h">
              <h2 id="map-h" className="text-lg font-semibold text-asphalt">
                Location
              </h2>
              <PointMap lat={p.lat} lng={p.lng} label={`Map showing ${p.name} in ${place}`} className="mt-3 h-64 sm:h-80" />
            </section>
          )}
        </div>

        <aside className="min-w-0 lg:sticky lg:top-[calc(var(--support-bar,0px)+1rem)] lg:self-start" aria-label="Contact the developer">
          <div className="space-y-4 rounded-panel border border-line bg-surface p-4">
            <h2 className="font-semibold text-asphalt">Ask {p.agency.name}</h2>
            {p.brochureUrl && (
              <a href={p.brochureUrl} target="_blank" rel="noopener noreferrer" className={`${linkClass} inline-flex min-h-11 items-center gap-1.5`}>
                <FileIcon className="h-4 w-4" /> Download the brochure (PDF)
              </a>
            )}
            <ContactButtons agent={p.agent} listing={contact} />
            <EnquiryForm
              listing={contact}
              endpoint={`/api/projects/${p.id}/enquiries`}
              greeting={`Hello, I'm interested in ${p.name}. Please send me the available units and payment plans.`}
            />
          </div>
        </aside>
      </div>

      {p.listings.length > 0 && (
        <section aria-labelledby="units-h" className="mx-auto mt-12 max-w-6xl px-4 sm:px-6">
          <h2 id="units-h" className="display-wide text-xl font-bold text-asphalt">
            Homes listed in {p.name}
          </h2>
          <ListingGrid listings={p.listings} className="mt-4" />
        </section>
      )}
    </article>
  );
}
