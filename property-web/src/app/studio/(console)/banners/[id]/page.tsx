"use client";

import { useParams, useSearchParams } from "next/navigation";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { api, toApiError, type ApiError } from "@/lib/api";
import { formatDay, formatStamp } from "@/lib/format";
import { formatMoney } from "@/lib/money";
import { BANNER_STATUS, statusOf } from "@/lib/status";
import type { BannerBookingDto } from "@/lib/types";
import { ApiErrorView, Button, Card, ErrorBox, Input, Notice, PageHeader, PageLoader, StatusBadge } from "@/components/ui";

/**
 * A banner booking, and the return page from the checkout: with `?reference=` it verifies the payment first (OPay adds `&cancelled=1`
 * when the buyer leaves; the check still runs in case the payment went through).
 */
export default function BannerPage() {
  const { id } = useParams<{ id: string }>();
  const sp = useSearchParams();
  const reference = sp.get("reference") ?? sp.get("trxref");
  const cancelled = sp.get("cancelled") === "1";
  const [banner, setBanner] = useState<BannerBookingDto | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [verifyError, setVerifyError] = useState<ApiError | null>(null);
  const [actionError, setActionError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const started = useRef<string | null>(null);

  useEffect(() => {
    const key = `${id}:${reference}:${attempt}`;
    if (started.current === key) return;
    started.current = key;
    const load = async () => {
      if (reference) {
        try {
          setBanner(await api<BannerBookingDto>(`/api/property/banners/${encodeURIComponent(id)}/verify`, { method: "POST", body: { reference } }));
          setVerifyError(null);
          return;
        } catch (e) {
          setVerifyError(toApiError(e));
        }
      }
      try {
        setBanner(await api<BannerBookingDto>(`/api/property/banners/${encodeURIComponent(id)}`));
      } catch (e) {
        setError(toApiError(e));
      }
    };
    void load();
  }, [id, reference, attempt]);

  async function cancel() {
    if (!window.confirm("Cancel this booking? Its weeks become free for others.")) return;
    setBusy(true);
    setActionError(null);
    try {
      setBanner(await api<BannerBookingDto>(`/api/property/banners/${encodeURIComponent(id)}/cancel`, { method: "POST" }));
    } catch (e) {
      setActionError(toApiError(e));
    } finally {
      setBusy(false);
    }
  }

  if (!banner && error) {
    return (
      <div>
        <PageHeader title="Banner ad" back="/studio/banners" />
        <ApiErrorView error={error} onRetry={() => setAttempt((a) => a + 1)} />
      </div>
    );
  }
  if (!banner) return <PageLoader label={reference ? "Confirming your payment…" : "Loading…"} />;
  const st = statusOf(BANNER_STATUS, banner.status);
  const editable = banner.status === "Pending" || banner.status === "InReview";

  return (
    <div className="space-y-4">
      <PageHeader title={banner.slotName} back="/studio/banners" subtitle={banner.cityName ?? "All search pages"} />
      {reference && banner.status === "InReview" && !verifyError && (
        <Notice tone="success">Payment confirmed. We&apos;ll check your banner before its first week; if we turn it down, you get your money back.</Notice>
      )}
      {reference && cancelled && banner.status === "Pending" && !verifyError && (
        <Notice tone="info">You left the checkout before paying, so this banner isn&apos;t booked. Its weeks are held for a few more minutes.</Notice>
      )}
      {banner.status === "Rejected" && banner.moderationNote && <Notice tone="warning">Not approved: {banner.moderationNote}</Notice>}
      {banner.refundMinor > 0 && (
        <Notice tone="info">
          {formatMoney(banner.refundMinor, banner.currency)} {banner.refundPending ? "is being refunded" : "was refunded"} to the card or account you paid with.
        </Notice>
      )}
      {verifyError && (
        <Notice tone="warning">
          We couldn&apos;t confirm the payment yet ({verifyError.message}). If money left your account, don&apos;t pay again.{" "}
          <button type="button" className="font-semibold underline" onClick={() => setAttempt((a) => a + 1)}>
            Check again
          </button>
        </Notice>
      )}
      <Card>
        { }
        <img src={banner.imageUrl} alt={banner.altText} className="h-auto w-full max-w-2xl rounded border border-line" />
        <dl className="mt-4 grid gap-3 sm:grid-cols-3">
          <div>
            <dt className="text-sm text-muted">Status</dt>
            <dd className="mt-0.5">
              <StatusBadge tone={st.tone}>{st.label}</StatusBadge>
            </dd>
          </div>
          <div>
            <dt className="text-sm text-muted">Weeks</dt>
            <dd className="font-semibold text-asphalt">
              {formatDay(banner.startsOn)} for {banner.weeks} week{banner.weeks === 1 ? "" : "s"}
            </dd>
          </div>
          <div>
            <dt className="text-sm text-muted">Amount</dt>
            <dd className="price text-asphalt">{formatMoney(banner.amountMinor, banner.currency)}</dd>
          </div>
          <div>
            <dt className="text-sm text-muted">Views</dt>
            <dd className="font-semibold text-asphalt">{banner.impressions}</dd>
          </div>
          <div>
            <dt className="text-sm text-muted">Clicks</dt>
            <dd className="font-semibold text-asphalt">{banner.clicks}</dd>
          </div>
          {banner.paidAt && (
            <div>
              <dt className="text-sm text-muted">Paid</dt>
              <dd className="font-semibold text-asphalt">{formatStamp(banner.paidAt)}</dd>
            </div>
          )}
        </dl>
        <p className="mt-3 text-sm text-muted">Views and clicks are simple counts. We don&apos;t track the people who see your banner.</p>
        <ErrorBox error={actionError} />
        {banner.status === "Pending" && (
          <Button variant="secondary" className="mt-4" loading={busy} onClick={cancel}>
            Cancel booking
          </Button>
        )}
      </Card>
      {editable && <CreativeForm banner={banner} onSaved={setBanner} />}
    </div>
  );
}

function CreativeForm({ banner, onSaved }: { banner: BannerBookingDto; onSaved: (b: BannerBookingDto) => void }) {
  const [linkUrl, setLinkUrl] = useState(banner.linkUrl);
  const [altText, setAltText] = useState(banner.altText);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [saved, setSaved] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      onSaved(await api<BannerBookingDto>(`/api/property/banners/${banner.id}/creative`, { method: "PUT", body: { linkUrl: linkUrl.trim(), altText: altText.trim() } }));
      setSaved(true);
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card>
      <form onSubmit={submit} className="space-y-3">
        <h2 className="font-semibold text-asphalt">Change the link or description</h2>
        <p className="text-sm text-muted">You can change these until the banner is approved.</p>
        <Input label="Where the banner links to" type="url" value={linkUrl} onChange={(e) => setLinkUrl(e.target.value)} error={error?.field("linkUrl")} />
        <Input label="Describe the banner" value={altText} maxLength={150} onChange={(e) => setAltText(e.target.value)} error={error?.field("altText")} />
        {saved && <Notice tone="success">Saved.</Notice>}
        <ErrorBox error={error && !error.field("linkUrl") && !error.field("altText") ? error : null} />
        <Button type="submit" variant="secondary" loading={busy}>
          Save changes
        </Button>
      </form>
    </Card>
  );
}
