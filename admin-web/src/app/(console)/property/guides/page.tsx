"use client";

import Link from "next/link";
import { RequireArea } from "@/components/console";
import { PlusIcon } from "@/components/icons";
import { EmptyState, ErrorPanel, Loading, PageHeader, Panel, StatusBadge, TableScroll, buttonClass } from "@/components/ui";
import { day } from "@/lib/format";
import type { ArticleSummaryDto } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function GuidesPage() {
  return (
    <RequireArea area="moderation">
      <Guides />
    </RequireArea>
  );
}

/** PropertyLink guides (area guides and renting tips): drafts and published ones. */
function Guides() {
  const { data, error, reload } = useApi<ArticleSummaryDto[]>("/api/admin/property/articles");
  return (
    <>
      <PageHeader
        title="Guides"
        subtitle="Area guides and renting tips on PropertyLink (/guides). Drafts are private; published guides are public, in the sitemap and listed on their areas' pages."
        action={
          <Link href="/property/guides/new" className={buttonClass("primary")}>
            <PlusIcon className="h-4 w-4" /> New guide
          </Link>
        }
      />
      <Panel flush>
        {error && <ErrorPanel error={error} onRetry={reload} className="m-3" />}
        {!data && !error && <Loading />}
        {data && data.length === 0 && <EmptyState title="No guides yet" text="Write the first area guide or renting tip." />}
        {data && data.length > 0 && (
          <TableScroll label="Guides">
            <table className="data-table min-w-[640px]">
              <thead>
                <tr>
                  <th>Title</th>
                  <th>Status</th>
                  <th>Tags</th>
                  <th>Published</th>
                  <th>Updated</th>
                </tr>
              </thead>
              <tbody>
                {data.map((a) => (
                  <tr key={a.id}>
                    <td>
                      <Link href={`/property/guides/${a.id}`} className="font-medium underline-offset-2 hover:underline">
                        {a.title}
                      </Link>
                      <span className="block font-mono text-xs text-muted">/guides/{a.slug}</span>
                    </td>
                    <td>{a.status === "Published" ? <StatusBadge tone="ok">Published</StatusBadge> : <StatusBadge tone="neutral">Draft</StatusBadge>}</td>
                    <td>{a.tags.join(", ") || "—"}</td>
                    <td>{a.publishedAt ? day(a.publishedAt) : "—"}</td>
                    <td>{day(a.updatedAt ?? a.createdAt)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}
      </Panel>
    </>
  );
}
