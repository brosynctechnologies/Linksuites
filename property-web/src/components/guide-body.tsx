import Link from "next/link";
import type { GuideBlock } from "@/lib/types";
import { ListingCard, ListingGrid } from "./listing-card";
import { cx, linkClass } from "./styles";

/** Typography for the guide's HTML (made by the API's safe markdown renderer, never raw HTML from the author). */
export const proseClass = cx(
  "text-[1.0625rem] leading-relaxed text-slate-800",
  "[&_h2]:mt-8 [&_h2]:text-xl [&_h2]:font-bold [&_h2]:text-asphalt",
  "[&_h3]:mt-6 [&_h3]:text-lg [&_h3]:font-semibold [&_h3]:text-asphalt",
  "[&_p]:mt-4 [&_ul]:mt-4 [&_ul]:list-disc [&_ul]:pl-6 [&_ol]:mt-4 [&_ol]:list-decimal [&_ol]:pl-6 [&_li]:mt-1",
  "[&_a]:font-medium [&_a]:text-adire [&_a]:underline [&_a]:underline-offset-2",
  "[&_blockquote]:mt-4 [&_blockquote]:border-l-4 [&_blockquote]:border-adire-line [&_blockquote]:pl-4 [&_blockquote]:text-slate-700",
  "[&_code]:rounded [&_code]:bg-plaster-2 [&_code]:px-1 [&_code]:text-[0.95em]",
  "[&_figure]:mt-6 [&_img]:w-full [&_img]:rounded-panel [&_figcaption]:mt-1 [&_figcaption]:text-sm [&_figcaption]:text-muted",
);

/** A guide's blocks: its text, embedded listing cards, and an area's best live homes. */
export function GuideBody({ blocks }: { blocks: GuideBlock[] }) {
  return (
    <div>
      {blocks.map((b, i) => {
        if (b.type === "html") return <div key={i} className={proseClass} dangerouslySetInnerHTML={{ __html: b.html }} />;
        if (b.type === "listing")
          return (
            <div key={i} className="mt-6 max-w-md">
              <ListingCard listing={b.listing} />
            </div>
          );
        return (
          <section key={i} aria-label={`Homes in ${b.area.name}`} className="mt-8">
            <div className="flex flex-wrap items-baseline justify-between gap-2">
              <h2 className="display-wide text-lg font-bold text-asphalt">Homes in {b.area.name}</h2>
              <Link href={`/areas/${b.area.slug}`} className={linkClass}>
                More about {b.area.name}
              </Link>
            </div>
            {b.listings.length > 0 ? (
              <ListingGrid listings={b.listings} className="mt-3 xl:grid-cols-3" />
            ) : (
              <p className="mt-2 text-sm text-muted">No live homes here right now.</p>
            )}
          </section>
        );
      })}
    </div>
  );
}
