"use client";

import Link from "next/link";
import { useState, type FormEvent } from "react";
import { RequireArea } from "@/components/console";
import { EditIcon, TrashIcon } from "@/components/icons";
import { useToast } from "@/components/toast";
import { Button, Checkbox, EmptyState, ErrorPanel, FormErrors, Input, Loading, PageHeader, Panel, ProductChip, SidePanel, StatusBadge, TableScroll } from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { money, num, stamp } from "@/lib/format";
import type { BusinessRow, Paged } from "@/lib/types";
import { qs, useApi } from "@/lib/use-api";

/** The products pay as you go is offered for, and the units each charges for (the API's limit keys). */
const PRODUCTS = [
  { key: "school", name: "SchoolLink", period: "term" },
  { key: "care", name: "CareLink", period: "month" },
] as const;

const UNIT_LABELS: Record<string, string> = { students: "Student", team_seats: "Staff login", patients: "Patient (monthly allowance)" };

interface PaygRate {
  tenantId: string;
  businessName: string;
  unitPrices: Record<string, number>;
  minimumMinor: number;
  note: string | null;
  setByName: string | null;
  at: string;
}

interface PaygBusiness {
  tenantId: string;
  name: string;
  periodEnd: string;
  paid: Record<string, number>;
  used: { students: number; staff: number; patientsSeen: number };
  patientsOver: number;
  overageOwedMinor: number;
  lastPaidAt: string | null;
  complimentary: boolean;
}

interface PaygSettings {
  product: string;
  enabled: boolean;
  units: string[];
  unitPrices: Record<string, number>;
  minimumMinor: number;
  planId: string;
  rates: PaygRate[];
  businesses: PaygBusiness[];
}

/** "500" or "500.50" naira → kobo; null when it isn't a price. */
function kobo(value: string): number | null {
  const v = value.trim().replace(/,/g, "");
  if (!/^\d+(\.\d{1,2})?$/.test(v)) return null;
  return Math.round(Number(v) * 100);
}

function nairaInput(minor: number | undefined): string {
  return minor === undefined ? "" : String(minor / 100);
}

function usedOf(b: PaygBusiness, unit: string): number {
  return unit === "students" ? b.used.students : unit === "team_seats" ? b.used.staff : b.used.patientsSeen;
}

export default function PaygPage() {
  return (
    <RequireArea area="money">
      <PageHeader
        title="Pay as you go"
        subtitle="SchoolLink and CareLink businesses pay for the people they have: per student and staff login for a term, or per staff login and patient a month. Turning it off hides it from new buyers; running periods carry on. New prices apply from each business's next payment."
      />
      <div className="space-y-6">
        {PRODUCTS.map((p) => (
          <ProductSection key={p.key} product={p.key} name={p.name} period={p.period} />
        ))}
      </div>
    </RequireArea>
  );
}

function ProductSection({ product, name, period }: { product: string; name: string; period: string }) {
  const { data, error, reload, setData } = useApi<PaygSettings>(`/api/platform/payg/${product}`);
  const [editingRate, setEditingRate] = useState<PaygRate | "new" | null>(null);
  const toast = useToast();

  if (error) return <ErrorPanel error={error} onRetry={reload} />;
  if (!data) return <Loading />;

  async function removeRate(rate: PaygRate) {
    try {
      await api(`/api/platform/payg/${product}/rates/${rate.tenantId}`, { method: "DELETE" });
      toast(`Special rate removed for ${rate.businessName}`);
      reload();
    } catch (e) {
      toast(toApiError(e).message);
    }
  }

  return (
    <section aria-labelledby={`payg-${product}`} className="space-y-4">
      <h2 id={`payg-${product}`} className="text-lg font-semibold text-graphite">
        {name}
      </h2>
      <SettingsPanel settings={data} period={period} onSaved={(next) => setData(next)} />

      <Panel
        title="Special rates"
        flush
        action={
          <Button variant="secondary" onClick={() => setEditingRate("new")}>
            Add a special rate
          </Button>
        }
      >
        {data.rates.length === 0 ? (
          <EmptyState title="No special rates" />
        ) : (
          <TableScroll label={`${name} special rates`}>
            <table className="data-table min-w-[640px]">
              <thead>
                <tr>
                  <th>Business</th>
                  {data.units.map((u) => (
                    <th key={u} className="num">
                      {UNIT_LABELS[u] ?? u}
                    </th>
                  ))}
                  <th className="num">Minimum</th>
                  <th>Note</th>
                  <th>Set by</th>
                  <th className="w-px">
                    <span className="sr-only">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {data.rates.map((r) => (
                  <tr key={r.tenantId}>
                    <td>
                      <Link href={`/businesses/${r.tenantId}`} className="font-medium underline-offset-2 hover:underline">
                        {r.businessName}
                      </Link>
                    </td>
                    {data.units.map((u) => (
                      <td key={u} className="num">
                        {r.unitPrices[u] !== undefined ? money(r.unitPrices[u]) : <span className="text-muted">{money(data.unitPrices[u])}</span>}
                      </td>
                    ))}
                    <td className="num">{money(r.minimumMinor)}</td>
                    <td className="max-w-[16rem] truncate">{r.note ?? ""}</td>
                    <td className="text-xs text-muted">
                      {r.setByName ?? ""} {stamp(r.at)}
                    </td>
                    <td>
                      <div className="flex gap-1">
                        <Button variant="ghost" aria-label={`Edit the rate for ${r.businessName}`} onClick={() => setEditingRate(r)}>
                          <EditIcon className="h-4 w-4" />
                        </Button>
                        <Button variant="ghost" aria-label={`Remove the rate for ${r.businessName}`} onClick={() => removeRate(r)}>
                          <TrashIcon className="h-4 w-4" />
                        </Button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}
      </Panel>

      <Panel title={`Businesses on pay as you go (${num(data.businesses.length)})`} flush>
        {data.businesses.length === 0 ? (
          <EmptyState title="No business has a period running" />
        ) : (
          <TableScroll label={`${name} businesses on pay as you go`}>
            <table className="data-table min-w-[720px]">
              <thead>
                <tr>
                  <th>Business</th>
                  {data.units.map((u) => (
                    <th key={u} className="num">
                      {UNIT_LABELS[u] ?? u}s used / paid
                    </th>
                  ))}
                  {product === "care" && <th className="num">Overage owed</th>}
                  <th>Paid to</th>
                  <th>Last paid</th>
                </tr>
              </thead>
              <tbody>
                {data.businesses.map((b) => (
                  <tr key={b.tenantId}>
                    <td>
                      <Link href={`/businesses/${b.tenantId}`} className="font-medium underline-offset-2 hover:underline">
                        {b.name}
                      </Link>{" "}
                      {b.complimentary && <StatusBadge tone="neutral">Comp</StatusBadge>}
                    </td>
                    {data.units.map((u) => (
                      <td key={u} className="num">
                        {num(usedOf(b, u))} / {num(b.paid[u] ?? 0)}
                      </td>
                    ))}
                    {product === "care" && (
                      <td className="num">
                        {b.overageOwedMinor > 0 ? money(b.overageOwedMinor) : ""}
                        {b.patientsOver > 0 && <span className="block text-xs text-wait">{num(b.patientsOver)} over this month</span>}
                      </td>
                    )}
                    <td>{stamp(b.periodEnd)}</td>
                    <td>{b.lastPaidAt ? stamp(b.lastPaidAt) : <span className="text-muted">Comp</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </TableScroll>
        )}
      </Panel>

      {editingRate && (
        <RateEditor
          product={product}
          name={name}
          settings={data}
          rate={editingRate === "new" ? null : editingRate}
          onClose={() => setEditingRate(null)}
          onSaved={(next) => {
            setData(next);
            setEditingRate(null);
            toast("Special rate saved");
          }}
        />
      )}
    </section>
  );
}

function SettingsPanel({ settings, period, onSaved }: { settings: PaygSettings; period: string; onSaved: (s: PaygSettings) => void }) {
  const [enabled, setEnabled] = useState(settings.enabled);
  const [prices, setPrices] = useState<Record<string, string>>(() => Object.fromEntries(settings.units.map((u) => [u, nairaInput(settings.unitPrices[u])])));
  const [minimum, setMinimum] = useState(nairaInput(settings.minimumMinor));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const toast = useToast();

  async function save(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setProblem(null);
    const unitPrices: Record<string, number> = {};
    for (const u of settings.units) {
      const v = kobo(prices[u] ?? "");
      if (v === null || v <= 0) {
        setProblem(`Enter a price above zero for each ${(UNIT_LABELS[u] ?? u).toLowerCase()}.`);
        return;
      }
      unitPrices[u] = v;
    }
    const minimumMinor = kobo(minimum);
    if (minimumMinor === null) {
      setProblem("Enter the minimum in naira (0 for none).");
      return;
    }
    setBusy(true);
    try {
      const next = await api<PaygSettings>(`/api/platform/payg/${settings.product}`, { method: "PUT", body: { enabled, unitPrices, minimumMinor } });
      onSaved(next);
      toast(enabled ? "Pay as you go saved and offered" : "Pay as you go saved and hidden");
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Panel title="Offer and prices">
      <form onSubmit={save} className="space-y-4">
        <Checkbox
          checked={enabled}
          onChange={setEnabled}
          label="Offer pay as you go"
          hint="Off hides it from businesses that don't have it. Businesses with a period running keep it to the end and can still add places."
        />
        <div className="grid gap-3 sm:grid-cols-3">
          {settings.units.map((u) => (
            <Input
              key={u}
              label={`${UNIT_LABELS[u] ?? u}, ₦ per ${u === "patients" ? "month" : period}`}
              inputMode="decimal"
              value={prices[u] ?? ""}
              onChange={(e) => setPrices((p) => ({ ...p, [u]: e.target.value }))}
              error={error?.field(`unitPrices.${u}`)}
            />
          ))}
          <Input
            label={`Least a ${period} costs, ₦`}
            inputMode="decimal"
            value={minimum}
            onChange={(e) => setMinimum(e.target.value)}
            error={error?.field("minimumMinor")}
          />
        </div>
        {problem && <ErrorPanel error={problem} />}
        <FormErrors error={error} fields={[...settings.units.map((u) => `unitPrices.${u}`), "minimumMinor"]} />
        <div className="flex flex-wrap items-center gap-3">
          <Button type="submit" loading={busy}>
            Save
          </Button>
          <p className="text-sm text-muted">
            Its features and other limits are the pay-as-you-go plan&apos;s, edited on{" "}
            <Link href="/money/plans" className="underline underline-offset-2">
              Plans
            </Link>
            .
          </p>
        </div>
      </form>
    </Panel>
  );
}

function RateEditor({ product, name, settings, rate, onClose, onSaved }: {
  product: string;
  name: string;
  settings: PaygSettings;
  rate: PaygRate | null;
  onClose: () => void;
  onSaved: (s: PaygSettings) => void;
}) {
  const [business, setBusiness] = useState<{ id: string; name: string } | null>(rate ? { id: rate.tenantId, name: rate.businessName } : null);
  const [search, setSearch] = useState("");
  const [prices, setPrices] = useState<Record<string, string>>(() =>
    Object.fromEntries(settings.units.map((u) => [u, rate?.unitPrices[u] !== undefined ? nairaInput(rate.unitPrices[u]) : ""])),
  );
  const [minimum, setMinimum] = useState(nairaInput(rate?.minimumMinor ?? settings.minimumMinor));
  const [note, setNote] = useState(rate?.note ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [problem, setProblem] = useState<string | null>(null);
  const query = search.trim();
  const found = useApi<Paged<BusinessRow>>(!business && query.length >= 2 ? `/api/platform/businesses${qs({ q: query, product, pageSize: 8 })}` : null);

  async function save(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setProblem(null);
    if (!business) {
      setProblem("Choose a business.");
      return;
    }
    const unitPrices: Record<string, number> = {};
    for (const u of settings.units) {
      if ((prices[u] ?? "").trim() === "") continue; // keeps the product price
      const v = kobo(prices[u]);
      if (v === null || v <= 0) {
        setProblem(`Enter a price above zero, or leave the ${(UNIT_LABELS[u] ?? u).toLowerCase()} price empty to keep ${money(settings.unitPrices[u])}.`);
        return;
      }
      unitPrices[u] = v;
    }
    if (Object.keys(unitPrices).length === 0) {
      setProblem("Enter at least one special price.");
      return;
    }
    const minimumMinor = kobo(minimum);
    if (minimumMinor === null) {
      setProblem("Enter the minimum in naira (0 for none).");
      return;
    }
    setBusy(true);
    try {
      onSaved(
        await api<PaygSettings>(`/api/platform/payg/${product}/rates/${business.id}`, {
          method: "PUT",
          body: { unitPrices, minimumMinor, note: note.trim() || null },
        }),
      );
    } catch (err) {
      setError(toApiError(err));
      setBusy(false);
    }
  }

  return (
    <SidePanel open onClose={onClose} title={rate ? `Special rate for ${rate.businessName}` : `New ${name} special rate`}>
      <form onSubmit={save} className="space-y-4">
        {business ? (
          <div className="flex items-center justify-between gap-2 text-sm">
            <span className="font-medium">{business.name}</span>
            {!rate && (
              <Button variant="secondary" onClick={() => setBusiness(null)}>
                Change
              </Button>
            )}
          </div>
        ) : (
          <div className="space-y-2">
            <Input label="Business" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search businesses by name" />
            {query.length >= 2 && found.data && (
              <ul className="divide-y divide-line rounded-control border border-line">
                {found.data.items.length === 0 && <li className="px-3 py-2 text-sm text-muted">No business matches.</li>}
                {found.data.items.map((b) => (
                  <li key={b.id} className="flex items-center justify-between gap-2 px-3 py-2 text-sm">
                    <span>
                      {b.name} <ProductChip product={b.product} />
                    </span>
                    <Button variant="secondary" onClick={() => setBusiness({ id: b.id, name: b.name })}>
                      Choose
                    </Button>
                  </li>
                ))}
              </ul>
            )}
          </div>
        )}
        {settings.units.map((u) => (
          <Input
            key={u}
            label={`${UNIT_LABELS[u] ?? u}, ₦`}
            inputMode="decimal"
            placeholder={`${settings.unitPrices[u] / 100} (product price)`}
            hint="Leave empty to keep the product price."
            value={prices[u] ?? ""}
            onChange={(e) => setPrices((p) => ({ ...p, [u]: e.target.value }))}
            error={error?.field(`unitPrices.${u}`)}
          />
        ))}
        <Input label="Least a period costs, ₦" inputMode="decimal" value={minimum} onChange={(e) => setMinimum(e.target.value)} error={error?.field("minimumMinor")} />
        <Input label="Note" value={note} maxLength={300} onChange={(e) => setNote(e.target.value)} hint="Why this business has its own price. Saved in the audit log." error={error?.field("note")} />
        {problem && <ErrorPanel error={problem} />}
        <FormErrors error={error} fields={[...settings.units.map((u) => `unitPrices.${u}`), "minimumMinor", "note"]} />
        <div className="flex gap-3">
          <Button type="submit" loading={busy}>
            Save special rate
          </Button>
          <Button variant="secondary" onClick={onClose} disabled={busy}>
            Cancel
          </Button>
        </div>
      </form>
    </SidePanel>
  );
}
