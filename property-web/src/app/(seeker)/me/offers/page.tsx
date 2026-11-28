"use client";

import { useState, type FormEvent } from "react";
import { api, toApiError, type ApiError } from "@/lib/api";
import { formatDay } from "@/lib/format";
import { useApi } from "@/lib/use-api";
import type { PartnerCategory, PartnerConsentDto, PartnerOffersDto } from "@/lib/types";
import { PartnerOffersField, partnerCategoryName } from "@/components/partner-offers";
import { ApiErrorView, Button, Card, ErrorBox, Input, Notice, PageHeader, PageLoader, SectionTitle, StatusBadge } from "@/components/ui";

const SOURCE: Record<PartnerConsentDto["source"], string> = { Enquiry: "On an enquiry", SavedSearch: "On a saved search", Profile: "From this page" };

/** Partner offers: what the seeker agreed to share, with whom and when; opt in here; withdraw any consent. */
export default function PartnerOffersPage() {
  const { data, error, reload, setData } = useApi<PartnerOffersDto>("/api/me/partner-offers");
  const [actionError, setActionError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  async function withdraw(c: PartnerConsentDto) {
    if (!window.confirm("Withdraw this consent? We'll ask the partners who have your details to delete them.")) return;
    setBusy(c.id);
    setActionError(null);
    try {
      setData(await api<PartnerOffersDto>(`/api/me/partner-offers/${c.id}/withdraw`, { method: "POST" }));
    } catch (e) {
      setActionError(toApiError(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <div className="space-y-6">
      <PageHeader
        title="Partner offers"
        subtitle="Offers from approved mortgage, moving and interior partners, only if you ask for them. Every time you said yes is listed here."
      />
      {!data && error && <ApiErrorView error={error} onRetry={reload} />}
      {!data && !error && <PageLoader />}
      {data && (
        <>
          <OptInForm onDone={setData} />
          <section>
            <SectionTitle>What you&apos;ve shared</SectionTitle>
            {actionError && <ErrorBox error={actionError} />}
            {data.consents.length === 0 ? (
              <p className="text-sm text-slate-700">Nothing. We never share your details with partners unless you tick a box asking for their offers.</p>
            ) : (
              <ul className="space-y-3">
                {data.consents.map((c) => (
                  <li key={c.id}>
                    <Card className="space-y-2 p-4">
                      <div className="flex flex-wrap items-center gap-2">
                        <span className="font-semibold text-asphalt">{c.categories.map(partnerCategoryName).join(", ")}</span>
                        {c.withdrawnAt ? <StatusBadge tone="neutral">Withdrawn {formatDay(c.withdrawnAt)}</StatusBadge> : <StatusBadge tone="seal">Active</StatusBadge>}
                      </div>
                      <p className="text-sm text-slate-600">
                        {SOURCE[c.source]}, {formatDay(c.createdAt)}
                      </p>
                      <p className="text-sm text-slate-700">
                        Shared:{" "}
                        {[
                          c.shared.name,
                          c.shared.phone,
                          c.shared.email,
                          c.shared.listingTitle,
                          c.shared.area && `area ${c.shared.area}`,
                          c.shared.budget && `budget ${c.shared.budget}`,
                        ]
                          .filter(Boolean)
                          .join(" · ")}
                      </p>
                      <p className="text-sm text-slate-700">
                        {c.sharedWith.length === 0
                          ? "Not sent to anyone (no partner in these categories needed it)."
                          : `Sent to ${c.sharedWith.map((w) => `${w.partnerName} (${formatDay(w.sentAt)})`).join(", ")}.`}
                      </p>
                      {!c.withdrawnAt && (
                        <Button variant="secondary" loading={busy === c.id} onClick={() => withdraw(c)}>
                          Withdraw consent
                        </Button>
                      )}
                    </Card>
                  </li>
                ))}
              </ul>
            )}
          </section>
        </>
      )}
    </div>
  );
}

function OptInForm({ onDone }: { onDone: (d: PartnerOffersDto) => void }) {
  const [offers, setOffers] = useState<PartnerCategory[]>([]);
  const [phone, setPhone] = useState("");
  const [area, setArea] = useState("");
  const [budget, setBudget] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [done, setDone] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      onDone(
        await api<PartnerOffersDto>("/api/me/partner-offers", {
          method: "POST",
          body: { categories: offers, phone: phone.trim() || null, area: area.trim() || null, budget: budget.trim() || null },
        }),
      );
      setOffers([]);
      setDone(true);
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <section>
      <SectionTitle>Ask for offers</SectionTitle>
      <form onSubmit={submit} className="space-y-3">
        <PartnerOffersField value={offers} onChange={setOffers} shares="your name, email and the details below" />
        <div className="grid gap-3 sm:grid-cols-3">
          <Input label="Phone (optional)" type="tel" autoComplete="tel" value={phone} onChange={(e) => setPhone(e.target.value)} error={error?.field("phone")} />
          <Input label="Area (optional)" value={area} onChange={(e) => setArea(e.target.value)} placeholder="Lekki, Lagos" error={error?.field("area")} />
          <Input label="Budget (optional)" value={budget} onChange={(e) => setBudget(e.target.value)} placeholder="₦3m a year" error={error?.field("budget")} />
        </div>
        {done && <Notice tone="success">Sent. Partners may contact you about these offers.</Notice>}
        <ErrorBox error={error} />
        <Button type="submit" loading={busy} disabled={offers.length === 0}>
          Send my details to partners
        </Button>
      </form>
    </section>
  );
}
