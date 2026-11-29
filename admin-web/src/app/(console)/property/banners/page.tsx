"use client";

import { RequireArea } from "@/components/console";
import { Queue } from "@/components/queue";
import { PageHeader, StatusBadge } from "@/components/ui";
import { api, ApiError } from "@/lib/api";
import { day, money, stamp } from "@/lib/format";
import type { AdminBannerDto } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function BannersQueuePage() {
  return (
    <RequireArea area="moderation">
      <BannersQueue />
    </RequireArea>
  );
}

/** Paid PropertyLink banner ads waiting for review. Approving lets the banner show in its weeks; rejecting refunds the agency in full. */
function BannersQueue() {
  const { data, error, reload, setData } = useApi<AdminBannerDto[]>("/api/admin/property/banners?status=InReview");

  return (
    <>
      <PageHeader
        title="Banner ads"
        subtitle="Paid banners waiting for review. Check the image, the description and where it links. Rejecting refunds the full payment through the provider that took it and sends your note to the agency."
      />
      <Queue
        items={data}
        error={error}
        reload={reload}
        config={{
          label: "Banner ads queue",
          getId: (b) => b.id,
          getTitle: (b) => `${b.businessName}: ${b.slotName}`,
          approveLabel: "Approve",
          rejectLabel: "Reject and refund",
          rejectNote: { label: "Note to the agency", prompt: (b) => `Tell ${b.businessName} why this banner can't run. They are refunded in full.`, required: true },
          decide: async (b, approve, note) => {
            // The decision names the creative version shown here: if the agency changed the banner since, the API refuses it (409
            // banner_changed) and the queue reloads so the new version can be looked at.
            try {
              await api(`/api/admin/property/banners/${b.id}/decision`, { method: "POST", body: { approve, note, creativeVersion: b.creativeVersion } });
            } catch (err) {
              if (err instanceof ApiError && err.code === "banner_changed") reload();
              throw err;
            }
            setData((xs) => (xs ?? []).filter((x) => x.id !== b.id));
            return approve ? "Banner approved" : "Banner rejected and refunded";
          },
          emptyTitle: "No banners waiting",
          emptyText: "Paid banner ads appear here before they can show.",
          renderRow: (b) => (
            <>
              <span className="flex items-center gap-2">
                <StatusBadge status={b.status === "InReview" ? "Pending" : b.status}>{b.status === "InReview" ? "In review" : undefined}</StatusBadge>
              </span>
              <span className="mt-1 block truncate font-medium">{b.businessName}</span>
              <span className="block truncate text-xs text-muted">
                {b.slotName}
                {b.cityName ? `, ${b.cityName}` : ""} · from {day(b.startsOn)}
              </span>
            </>
          ),
          renderDetail: (b) => (
            <div className="space-y-4 text-sm">
              <figure>
                <img src={b.imageUrl} alt={b.altText} width={b.width} height={b.height} className="h-auto w-full max-w-3xl rounded-control border border-line bg-concrete" />
                <figcaption className="mt-1 text-xs text-muted">
                  Description read to screen readers: &ldquo;{b.altText}&rdquo;
                </figcaption>
              </figure>
              <dl className="grid grid-cols-[max-content_1fr] gap-x-4 gap-y-1.5">
                <dt className="text-muted">Agency</dt>
                <dd>{b.businessName}</dd>
                <dt className="text-muted">Slot</dt>
                <dd>
                  {b.slotName} ({b.width}×{b.height}){b.cityName ? `, ${b.cityName}` : ""}
                </dd>
                <dt className="text-muted">Weeks</dt>
                <dd>
                  {day(b.startsOn)} to {day(b.endsOn)} ({b.weeks})
                </dd>
                <dt className="text-muted">Links to</dt>
                <dd className="break-all">
                  <a href={b.linkUrl} target="_blank" rel="noopener noreferrer nofollow" className="underline">
                    {b.linkUrl}
                  </a>
                </dd>
                <dt className="text-muted">Paid</dt>
                <dd className="tnum">
                  {money(b.amountMinor, b.currency)} · {stamp(b.paidAt)}
                </dd>
              </dl>
            </div>
          ),
        }}
      />
    </>
  );
}
