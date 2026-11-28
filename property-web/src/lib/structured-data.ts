// schema.org JSON-LD for the public marketplace pages. These describe the agency's own homes and prices, which stay
// public: only PropertyLink's plan prices are kept off the site. Undefined fields drop out when serialised.

import { APP_NAME, SITE_URL } from "./config";
import { listingPath, projectPath } from "./format";
import { purposePath } from "./search";
import type { AgencyCardDto, AgentCardDto, ArticleDto, ListingDetailDto, LocationDto, ProjectDetailDto } from "./types";

const abs = (path: string) => `${SITE_URL}${path}`;
const naira = (minor: number) => String(minor / 100);

const UNIT: Record<string, string> = { Year: "year", Month: "month", Night: "night" };

function postalAddress(breadcrumb: LocationDto[], street?: string | null) {
  const area = breadcrumb.findLast((b) => b.kind === "Area") ?? breadcrumb[breadcrumb.length - 1];
  const city = breadcrumb.find((b) => b.kind === "City");
  const state = breadcrumb.find((b) => b.kind === "State");
  return {
    "@type": "PostalAddress",
    streetAddress: street || undefined,
    addressLocality: [area?.name, city && city.slug !== area?.slug ? city.name : undefined].filter(Boolean).join(", ") || undefined,
    addressRegion: state?.name,
    addressCountry: "NG",
  };
}

function agencyRef(agency: AgencyCardDto) {
  return { "@type": "RealEstateAgent", name: agency.name, url: abs(`/agencies/${agency.slug}`), logo: agency.logoUrl ?? undefined };
}

/** A listing page: the listing with its home and the agency's offer, plus the breadcrumb trail. */
export function listingJsonLd(l: ListingDetailDto) {
  const url = abs(listingPath(l.agency.slug, l.slug));
  const base = purposePath(l.purpose);
  const purposeName = l.purpose === "Sale" ? "Buy" : l.purpose === "ShortLet" ? "Short-let" : "Rent";
  const price = naira(l.priceMinor);
  const unit = UNIT[l.pricePeriod];
  return {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "RealEstateListing",
        "@id": `${url}#listing`,
        url,
        name: l.title,
        description: l.description ? l.description.slice(0, 500) : undefined,
        datePosted: l.publishedAt ?? undefined,
        image: l.photos.slice(0, 6).map((p) => p.fullUrl),
        provider: { "@type": "Organization", name: APP_NAME, url: abs("/") },
        mainEntity: {
          "@type": "Accommodation",
          name: l.title,
          numberOfBedrooms: l.bedrooms || undefined,
          numberOfBathroomsTotal: l.bathrooms || undefined,
          floorSize: l.sizeSqm ? { "@type": "QuantitativeValue", value: l.sizeSqm, unitCode: "MTK" } : undefined,
          amenityFeature: l.amenities.length ? l.amenities.map((a) => ({ "@type": "LocationFeatureSpecification", name: a.name, value: true })) : undefined,
          address: postalAddress(l.breadcrumb, l.address),
          geo: { "@type": "GeoCoordinates", latitude: l.lat, longitude: l.lng },
        },
        offers: {
          "@type": "Offer",
          url,
          price,
          priceCurrency: l.currency,
          priceSpecification: unit ? { "@type": "UnitPriceSpecification", price, priceCurrency: l.currency, unitText: unit } : undefined,
          businessFunction: l.purpose === "Sale" ? "http://purl.org/goodrelations/v1#Sell" : "http://purl.org/goodrelations/v1#LeaseOut",
          availability: "https://schema.org/InStock",
          offeredBy: agencyRef(l.agency),
        },
      },
      {
        "@type": "BreadcrumbList",
        itemListElement: [
          { "@type": "ListItem", position: 1, name: purposeName, item: abs(base) },
          ...l.breadcrumb.map((b, i) => ({ "@type": "ListItem", position: i + 2, name: b.name, item: abs(`${base}/${b.slug}`) })),
          { "@type": "ListItem", position: l.breadcrumb.length + 2, name: l.title, item: url },
        ],
      },
    ],
  };
}

/**
 * A developer's project page: the estate as a schema.org Residence (a Place) with its address and pin, each house type as an
 * Accommodation inside it, offered by the developer from its price; plus the breadcrumb trail.
 */
export function projectJsonLd(p: ProjectDetailDto) {
  const url = abs(projectPath(p.agency.slug, p.slug));
  return {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "Residence",
        "@id": `${url}#estate`,
        url,
        name: p.name,
        description: p.description ? p.description.slice(0, 500) : undefined,
        image: p.photos.slice(0, 6).map((ph) => ph.fullUrl ?? ph.cardUrl).filter(Boolean),
        address: postalAddress(p.breadcrumb, p.address),
        geo: p.lat !== null && p.lng !== null ? { "@type": "GeoCoordinates", latitude: p.lat, longitude: p.lng } : undefined,
        containsPlace: p.houseTypes.length
          ? p.houseTypes.map((h) => ({
              "@type": "Accommodation",
              name: h.name,
              numberOfBedrooms: h.bedrooms || undefined,
              floorSize: h.sizeSqm ? { "@type": "QuantitativeValue", value: h.sizeSqm, unitCode: "MTK" } : undefined,
              offers: {
                "@type": "Offer",
                url,
                price: naira(h.priceMinor),
                priceCurrency: p.currency,
                businessFunction: "http://purl.org/goodrelations/v1#Sell",
                availability: p.stage === "SoldOut" || h.unitsAvailable === 0 ? "https://schema.org/SoldOut" : p.stage === "Completed" ? "https://schema.org/InStock" : "https://schema.org/PreOrder",
                offeredBy: agencyRef(p.agency),
              },
            }))
          : undefined,
      },
      {
        "@type": "BreadcrumbList",
        itemListElement: [
          { "@type": "ListItem", position: 1, name: "Projects", item: abs("/projects") },
          { "@type": "ListItem", position: 2, name: p.name, item: url },
        ],
      },
    ],
  };
}

/** A guide: a schema.org Article published by PropertyLink, about the places it covers, plus the breadcrumb trail. */
export function articleJsonLd(a: ArticleDto) {
  const url = abs(`/guides/${a.slug}`);
  const publisher = { "@type": "Organization", name: APP_NAME, url: abs("/") };
  return {
    "@context": "https://schema.org",
    "@graph": [
      {
        "@type": "Article",
        "@id": `${url}#article`,
        mainEntityOfPage: url,
        url,
        headline: a.title.slice(0, 110),
        description: a.summary || undefined,
        image: a.coverUrl ? [a.coverUrl] : undefined,
        datePublished: a.publishedAt ?? undefined,
        dateModified: a.updatedAt ?? a.publishedAt ?? undefined,
        author: a.authorName ? { "@type": "Person", name: a.authorName } : publisher,
        publisher,
        keywords: a.tags.length ? a.tags.join(", ") : undefined,
        about: a.areas.length ? a.areas.map((p) => ({ "@type": "Place", name: p.name, url: abs(`/areas/${p.slug}`) })) : undefined,
      },
      {
        "@type": "BreadcrumbList",
        itemListElement: [
          { "@type": "ListItem", position: 1, name: "Guides", item: abs("/guides") },
          { "@type": "ListItem", position: 2, name: a.title, item: url },
        ],
      },
    ],
  };
}

/** An agency's page: the business, its address and phone, and its rating from seekers' reviews when it has one. */
export function agencyJsonLd(agency: AgencyCardDto, extra: { bio: string | null; address: string | null; ratingAverage: number; ratingCount: number }) {
  return {
    "@context": "https://schema.org",
    ...agencyRef(agency),
    description: extra.bio ?? undefined,
    image: agency.logoUrl ?? undefined,
    telephone: agency.phone ?? undefined,
    address: extra.address ? { "@type": "PostalAddress", streetAddress: extra.address, addressCountry: "NG" } : undefined,
    aggregateRating:
      extra.ratingCount > 0 ? { "@type": "AggregateRating", ratingValue: extra.ratingAverage.toFixed(1), reviewCount: extra.ratingCount, bestRating: 5 } : undefined,
  };
}

/** An agent's page: the agent as an estate agent working for their agency. */
export function agentJsonLd(agent: AgentCardDto, agency: AgencyCardDto, bio: string | null) {
  return {
    "@context": "https://schema.org",
    "@type": "RealEstateAgent",
    name: agent.displayName,
    url: abs(`/agents/${agent.slug}`),
    image: agent.photoUrl ?? undefined,
    description: bio ?? undefined,
    telephone: agent.phone ?? undefined,
    parentOrganization: agencyRef(agency),
    aggregateRating:
      agent.ratingCount > 0 ? { "@type": "AggregateRating", ratingValue: agent.ratingAverage.toFixed(1), reviewCount: agent.ratingCount, bestRating: 5 } : undefined,
  };
}
