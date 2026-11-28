"use client";

import Link from "next/link";
import { useEffect, useState, type FormEvent } from "react";
import { api, asList, toApiError, type ApiError } from "@/lib/api";
import { formatDay } from "@/lib/format";
import { formatMoney } from "@/lib/money";
import { useCan } from "@/lib/permissions";
import { BANNER_STATUS, statusOf } from "@/lib/status";
import { useApi } from "@/lib/use-api";
import type { BannerBookingDto, BannerImageDto, BannerPurchaseDto, BannerSlotDto, BannerWeekDto } from "@/lib/types";
import { ChartIcon } from "@/components/icons";
import { ApiErrorView, Button, Card, EmptyState, ErrorBox, Input, NoAccess, Notice, PageHeader, PageLoader, SectionTitle, Select, StatusBadge } from "@/components/ui";

interface Options {
  slots: BannerSlotDto[];
  cities: { slug: string; name: string }[];
}

/** Banner ads: book a slot by the week, pay, and follow review, impressions and clicks. Owners and admins only. */
export default function BannersPage() {
  const canBuy = useCan("money.manage");
  const { data, error, reload } = useApi<BannerBookingDto[]>(canBuy ? "/api/property/banners" : null);
  const options = useApi<Options>(canBuy ? "/api/property/banner-options" : null);
  const list = asList(data);
  if (!canBuy) return <NoAccess text="Only the owner or an admin can book banner ads." />;

  return (
    <div className="space-y-5">
      <PageHeader
        title="Banner ads"
        subtitle="A banner on search results or on a city's pages, booked by the week (Monday to Sunday). We check every banner before it shows; if we turn one down, you get your money back."
      />
      <Card>
        <SectionTitle>Book a banner</SectionTitle>
        {options.error && <ApiErrorView error={options.error} onRetry={options.reload} />}
        {!options.data && !options.error && <PageLoader />}
        {options.data && <BookForm options={options.data} />}
      </Card>

      <section aria-labelledby="mine-h">
        <h2 id="mine-h" className="mb-3 font-semibold text-asphalt">
          Your banners
        </h2>
        {!data && error && <ApiErrorView error={error} onRetry={reload} />}
        {!data && !error && <PageLoader />}
        {data && list.length === 0 && <EmptyState icon={<ChartIcon />} title="No banners yet" text="Book your first week above." />}
        {list.length > 0 && (
          <ul className="divide-y divide-line-soft overflow-hidden rounded-panel border border-line bg-surface">
            {list.map((b) => {
              const st = statusOf(BANNER_STATUS, b.status);
              return (
                <li key={b.id}>
                  <Link href={`/studio/banners/${b.id}`} className="flex flex-wrap items-center gap-3 px-4 py-3 hover:bg-plaster">
                    { }
                    <img src={b.imageUrl} alt="" className="h-10 w-32 shrink-0 rounded object-cover" />
                    <span className="min-w-0 flex-1">
                      <span className="block font-medium text-asphalt">
                        {b.slotName}
                        {b.cityName ? `, ${b.cityName}` : ""}
                      </span>
                      <span className="block text-sm text-muted">
                        {formatDay(b.startsOn)} for {b.weeks} week{b.weeks === 1 ? "" : "s"} · {formatMoney(b.amountMinor, b.currency)} · {b.impressions} views ·{" "}
                        {b.clicks} clicks
                      </span>
                    </span>
                    <StatusBadge tone={st.tone}>{st.label}</StatusBadge>
                  </Link>
                </li>
              );
            })}
          </ul>
        )}
      </section>
    </div>
  );
}

function BookForm({ options }: { options: Options }) {
  const [slotCode, setSlotCode] = useState(options.slots[0]?.code ?? "");
  const slot = options.slots.find((s) => s.code === slotCode);
  const [city, setCity] = useState("");
  const [startsOn, setStartsOn] = useState("");
  const [weeks, setWeeks] = useState(1);
  const [image, setImage] = useState<BannerImageDto | null>(null);
  const [uploading, setUploading] = useState(false);
  const [linkUrl, setLinkUrl] = useState("https://");
  const [altText, setAltText] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const weeksPath = slot && (!slot.needsCity || city) ? `/api/property/banner-slots/${slot.code}/weeks${city ? `?city=${encodeURIComponent(city)}` : ""}` : null;
  const free = useApi<BannerWeekDto[]>(weeksPath);

  // Poll a processing image until it's ready or failed.
  useEffect(() => {
    if (!image || image.status !== "Processing") return;
    const t = window.setTimeout(async () => {
      try {
        setImage(await api<BannerImageDto>(`/api/property/banner-images/${image.id}`));
      } catch (e) {
        setError(toApiError(e));
      }
    }, 2000);
    return () => window.clearTimeout(t);
  }, [image]);

  async function upload(file: File | undefined) {
    if (!file || !slot) return;
    setUploading(true);
    setError(null);
    const fd = new FormData();
    fd.append("file", file);
    fd.append("slot", slot.code);
    try {
      setImage(await api<BannerImageDto>("/api/property/banner-images", { method: "POST", body: fd }));
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setUploading(false);
    }
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!slot || !image) return;
    setBusy(true);
    setError(null);
    try {
      const purchase = await api<BannerPurchaseDto>("/api/property/banners", {
        method: "POST",
        body: { slot: slot.code, city: slot.needsCity ? city : null, startsOn, weeks, imageId: image.id, linkUrl: linkUrl.trim(), altText: altText.trim() },
      });
      window.location.assign(purchase.authorizationUrl);
    } catch (err) {
      setError(toApiError(err));
      setBusy(false);
      free.reload();
    }
  }

  const chosenWeeks = (free.data ?? []).filter((w) => w.startsOn >= startsOn).slice(0, weeks);
  const full = startsOn !== "" && (chosenWeeks.length < weeks || chosenWeeks.some((w) => w.remaining === 0));

  return (
    <form onSubmit={submit} className="space-y-4">
      <div className="grid gap-3 sm:grid-cols-2">
        <Select
          label="Slot"
          value={slotCode}
          onChange={(e) => {
            setSlotCode(e.target.value);
            setImage(null);
            setStartsOn("");
          }}
        >
          {options.slots.map((s) => (
            <option key={s.code} value={s.code}>
              {s.name} ({s.width}×{s.height}), {formatMoney(s.weeklyPriceMinor, s.currency)} a week
            </option>
          ))}
        </Select>
        {slot?.needsCity && (
          <Select label="City" value={city} onChange={(e) => setCity(e.target.value)} error={error?.field("city")}>
            <option value="">Choose a city</option>
            {options.cities.map((c) => (
              <option key={c.slug} value={c.slug}>
                {c.name}
              </option>
            ))}
          </Select>
        )}
      </div>
      {slot && <p className="text-sm text-muted">{slot.description} Up to {slot.capacity} banners share it each week, taking turns.</p>}

      {free.data && (
        <div className="grid gap-3 sm:grid-cols-2">
          <Select label="First week" value={startsOn} onChange={(e) => setStartsOn(e.target.value)} error={error?.field("startsOn")}>
            <option value="">Choose a Monday</option>
            {free.data.map((w) => (
              <option key={w.startsOn} value={w.startsOn} disabled={w.remaining === 0}>
                Week of {formatDay(w.startsOn)} {w.remaining === 0 ? "(fully booked)" : `(${w.remaining} left)`}
              </option>
            ))}
          </Select>
          <Select label="Weeks" value={String(weeks)} onChange={(e) => setWeeks(Number(e.target.value))} error={error?.field("weeks")}>
            {[1, 2, 3, 4, 5, 6, 7, 8].map((n) => (
              <option key={n} value={n}>
                {n} week{n === 1 ? "" : "s"}
              </option>
            ))}
          </Select>
        </div>
      )}
      {full && <Notice tone="warning">One of those weeks is fully booked. Choose other weeks.</Notice>}

      {slot && (
        <div>
          <label className="block text-sm font-medium text-slate-700" htmlFor="banner-file">
            Banner image ({slot.width}×{slot.height} pixels, JPEG, PNG or WebP)
          </label>
          <input
            id="banner-file"
            type="file"
            accept="image/jpeg,image/png,image/webp"
            disabled={uploading}
            onChange={(e) => void upload(e.target.files?.[0])}
            className="mt-1 block w-full text-sm"
          />
          {uploading && <p className="mt-1 text-sm text-muted">Uploading…</p>}
          {image?.status === "Processing" && <p className="mt-1 text-sm text-muted">Preparing the image…</p>}
          {image?.status === "Failed" && <p className="mt-1 text-sm text-brick-dark">{image.error}</p>}
          {image?.status === "Ready" && image.url && (
             
            <img src={image.url} alt="Your banner" className="mt-2 h-auto w-full max-w-xl rounded border border-line" />
          )}
          {error?.field("imageId") && <p className="mt-1 text-sm text-brick-dark">{error.field("imageId")}</p>}
        </div>
      )}
      <Input label="Where the banner links to" type="url" value={linkUrl} onChange={(e) => setLinkUrl(e.target.value)} error={error?.field("linkUrl")} />
      <Input
        label="Describe the banner"
        hint="Read aloud to people who can't see it, e.g. “New 3-bed homes in Lekki from ₦85m”."
        value={altText}
        maxLength={150}
        onChange={(e) => setAltText(e.target.value)}
        error={error?.field("altText")}
      />
      <ErrorBox error={error && !["city", "startsOn", "weeks", "imageId", "linkUrl", "altText"].some((f) => error.field(f)) ? error : null} />
      {slot && startsOn && (
        <p className="text-sm text-slate-700">
          Total: <span className="price">{formatMoney(slot.weeklyPriceMinor * weeks, slot.currency)}</span>. Your weeks are held for 30 minutes while you pay.
        </p>
      )}
      <Button type="submit" loading={busy} disabled={!slot || !startsOn || image?.status !== "Ready" || full || (slot.needsCity && !city)}>
        Pay and send for review
      </Button>
    </form>
  );
}
