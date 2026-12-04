"use client";

import { useMemo, useState, type FormEvent } from "react";
import { RequireArea, useAdmin } from "@/components/console";
import { useToast } from "@/components/toast";
import {
  Button,
  Checkbox,
  EmptyState,
  ErrorPanel,
  FormErrors,
  Input,
  Loading,
  Mono,
  PageHeader,
  Panel,
  ProductChip,
  Select,
  SidePanel,
  StatusBadge,
  TableScroll,
  Textarea,
} from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { stamp } from "@/lib/format";
import { PRODUCTS, productName } from "@/lib/products";
import { can } from "@/lib/roles";
import type {
  BusinessRow,
  EffectiveFeaturesDto,
  FeatureAdminDto,
  FeatureBusinessRef,
  FeatureRuleMode,
  FeatureState,
  FeatureUserRef,
  Paged,
  PlanDto,
  SaveFeatureRuleRequest,
  UserRow,
} from "@/lib/types";
import { qs, useApi } from "@/lib/use-api";

const MODE_LABEL: Record<FeatureRuleMode, string> = {
  Default: "Default (follows the plans)",
  Off: "Off for everyone",
  On: "On for everyone",
  Plans: "On only for selected plans",
};
const STATE_TONE: Record<FeatureState, "ok" | "stop" | "wait"> = { On: "ok", Off: "stop", Upgrade: "wait" };
const STATE_LABEL: Record<FeatureState, string> = { On: "On", Off: "Off", Upgrade: "Not on their plan" };
const FIELDS = ["mode", "planIds", "businessesOn", "businessesOff", "usersOn", "usersOff", "note"];
const PRODUCT_ORDER = [...PRODUCTS.map((p) => p.key as string), "platform"];

export default function FeaturesPage() {
  return (
    <RequireArea area="features">
      <Features />
    </RequireArea>
  );
}

function overrideCount(f: FeatureAdminDto) {
  return f.businessesOn.length + f.businessesOff.length + f.usersOn.length + f.usersOff.length;
}

function Features() {
  const { user } = useAdmin();
  const canEdit = can(user.platformRole, "features.edit");
  const toast = useToast();
  const { data, error, reload } = useApi<FeatureAdminDto[]>("/api/platform/features");
  const [product, setProduct] = useState("");
  const [search, setSearch] = useState("");
  const [editing, setEditing] = useState<FeatureAdminDto | null>(null);
  const term = search.trim().toLowerCase();
  const list = useMemo(
    () =>
      (data ?? []).filter(
        (f) => (!product || f.product === product) && (!term || f.name.toLowerCase().includes(term) || f.key.includes(term) || f.description.toLowerCase().includes(term)),
      ),
    [data, product, term],
  );
  const groups = PRODUCT_ORDER.map((p) => ({ product: p, items: list.filter((f) => f.product === p) })).filter((g) => g.items.length > 0);
  const changed = (data ?? []).filter((f) => f.mode !== "Default" || overrideCount(f) > 0).length;

  return (
    <>
      <PageHeader
        title="Features"
        subtitle={`Every feature of every app. Default follows the plans; you can turn a feature off or on for everyone, limit it to chosen plans, and force it on or off for named businesses and users. A user override beats a business override, which beats the rule. Features switched by a plan limit (marked "Plan switch") take business overrides only: the limit belongs to the whole business. Numeric plan limits still apply. Changes reach the apps within a minute and are in the audit log.${data ? ` ${data.length} features, ${changed} changed from Default.` : ""}`}
      />
      <WhyPanel />
      <div className="mb-3 flex flex-wrap items-end gap-3">
        <Select label="App" value={product} onChange={(e) => setProduct(e.target.value)} className="w-48">
          <option value="">All apps</option>
          {PRODUCT_ORDER.map((p) => (
            <option key={p} value={p}>
              {productName(p)}
            </option>
          ))}
        </Select>
        <Input label="Search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Name or key" className="w-64" />
      </div>
      {error && <ErrorPanel error={error} onRetry={reload} className="mb-4" />}
      {!data && !error && <Loading />}
      {data && groups.length === 0 && <EmptyState title="No feature matches" />}
      <div className="space-y-4">
        {groups.map((g) => (
          <Panel key={g.product} title={`${productName(g.product)} (${g.items.length})`} flush>
            <TableScroll label={`${productName(g.product)} features`}>
              <table className="data-table min-w-[860px]">
                <thead>
                  <tr>
                    <th>Feature</th>
                    <th>Rule</th>
                    <th>Overrides</th>
                    <th>Changed</th>
                    {canEdit && (
                      <th className="w-px">
                        <span className="sr-only">Actions</span>
                      </th>
                    )}
                  </tr>
                </thead>
                <tbody>
                  {g.items.map((f) => (
                    <tr key={f.key} className="align-top">
                      <td className="max-w-[26rem]">
                        <span className="font-medium">{f.name}</span> {f.core && <StatusBadge tone="neutral">Core</StatusBadge>}
                        <span className="block text-sm text-muted">{f.description}</span>
                        <Mono className="text-xs">{f.key}</Mono>
                        {f.gateKey && <span className="block text-xs text-muted">Plan switch: {f.gateKey}</span>}
                        {f.countKey && <span className="block text-xs text-muted">Plan limit: {f.countKey}</span>}
                      </td>
                      <td>
                        <StatusBadge tone={f.mode === "Off" ? "stop" : f.mode === "Default" ? "neutral" : "ok"}>{MODE_LABEL[f.mode]}</StatusBadge>
                        {f.mode === "Plans" && <span className="block text-xs text-muted">{f.plans.map((p) => p.name || p.id).join(", ")}</span>}
                        {f.note && <span className="block max-w-[16rem] text-xs text-muted">{f.note}</span>}
                      </td>
                      <td className="text-sm">
                        {overrideCount(f) === 0 ? (
                          <span className="text-muted">None</span>
                        ) : (
                          <ul className="space-y-0.5">
                            {f.businessesOn.length > 0 && <li>On for {names(f.businessesOn)}</li>}
                            {f.businessesOff.length > 0 && <li>Off for {names(f.businessesOff)}</li>}
                            {f.usersOn.length > 0 && <li>On for users {names(f.usersOn)}</li>}
                            {f.usersOff.length > 0 && <li>Off for users {names(f.usersOff)}</li>}
                          </ul>
                        )}
                      </td>
                      <td className="tnum text-sm">
                        {f.updatedAt ? stamp(f.updatedAt) : <span className="text-muted">Never</span>}
                        {f.updatedByName && <span className="block text-xs text-muted">{f.updatedByName}</span>}
                      </td>
                      {canEdit && (
                        <td>
                          <Button variant="secondary" onClick={() => setEditing(f)}>
                            Edit
                          </Button>
                        </td>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
          </Panel>
        ))}
      </div>

      <SidePanel open={!!editing} onClose={() => setEditing(null)} title={editing ? `${editing.name} (${productName(editing.product)})` : ""}>
        {editing && (
          <RuleForm
            key={editing.key}
            feature={editing}
            onSaved={() => {
              toast("Feature saved");
              setEditing(null);
              reload();
            }}
          />
        )}
      </SidePanel>
    </>
  );
}

function names(list: { name: string; id: string }[]) {
  const shown = list.slice(0, 3).map((x) => x.name || x.id.slice(0, 8));
  return list.length > 3 ? `${shown.join(", ")} and ${list.length - 3} more` : shown.join(", ");
}

function RuleForm({ feature, onSaved }: { feature: FeatureAdminDto; onSaved: () => void }) {
  const [mode, setMode] = useState<FeatureRuleMode>(feature.mode);
  const [planIds, setPlanIds] = useState<string[]>(feature.plans.map((p) => p.id));
  const [businessesOn, setBusinessesOn] = useState<FeatureBusinessRef[]>(feature.businessesOn);
  const [businessesOff, setBusinessesOff] = useState<FeatureBusinessRef[]>(feature.businessesOff);
  const [usersOn, setUsersOn] = useState<FeatureUserRef[]>(feature.usersOn);
  const [usersOff, setUsersOff] = useState<FeatureUserRef[]>(feature.usersOff);
  const [note, setNote] = useState(feature.note ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const plans = useApi<PlanDto[]>(mode === "Plans" ? "/api/platform/plans" : null);
  const productPlans = (plans.data ?? []).filter((p) => feature.product === "platform" || p.product === feature.product);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    const body: SaveFeatureRuleRequest = {
      mode,
      planIds: mode === "Plans" ? planIds : [],
      businessesOn: businessesOn.map((b) => b.id),
      businessesOff: businessesOff.map((b) => b.id),
      // A feature switched by a plan limit takes business overrides only (the limit belongs to the whole business).
      usersOn: feature.gateKey ? [] : usersOn.map((u) => u.id),
      usersOff: feature.gateKey ? [] : usersOff.map((u) => u.id),
      note: note.trim() || null,
    };
    try {
      await api(`/api/platform/features/${encodeURIComponent(feature.key)}`, { method: "PUT", body });
      onSaved();
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} className="space-y-5" noValidate>
      <div className="space-y-1 text-sm">
        <p>{feature.description}</p>
        <p className="text-xs text-muted">
          <Mono>{feature.key}</Mono>
          {feature.routes.length > 0 && <> · gates {feature.routes.join(", ")}</>}
        </p>
        {feature.gateKey && <p className="text-xs text-muted">Under Default, the plan switch {feature.gateKey} decides. A rule or override here rewrites it for the business.</p>}
        {feature.countKey && <p className="text-xs text-muted">The plan limit {feature.countKey} still applies when it is on.</p>}
      </div>

      <Select label="Rule" value={mode} onChange={(e) => setMode(e.target.value as FeatureRuleMode)} error={error?.field("mode")}>
        {(Object.keys(MODE_LABEL) as FeatureRuleMode[]).map((m) => (
          <option key={m} value={m}>
            {MODE_LABEL[m]}
          </option>
        ))}
      </Select>
      {mode === "Off" && feature.core && (
        <p className="rounded-control border border-stop/40 bg-stop-wash px-3 py-2 text-sm text-stop">
          This is a core feature: with it off, the app is of little use to the businesses that lose it.
        </p>
      )}
      {mode === "Plans" && (
        <fieldset className="space-y-1">
          <legend className="text-sm font-semibold">Plans that have it</legend>
          {plans.error && <ErrorPanel error={plans.error} onRetry={plans.reload} />}
          {!plans.data && !plans.error && <Loading />}
          {productPlans.map((p) => (
            <Checkbox
              key={p.id}
              checked={planIds.includes(p.id)}
              onChange={(v) => setPlanIds((ids) => (v ? [...ids, p.id] : ids.filter((x) => x !== p.id)))}
              label={
                <>
                  {feature.product === "platform" && <ProductChip product={p.product} />} {p.name} <Mono className="text-xs">{p.code}</Mono>
                </>
              }
              hint={p.isHidden ? "Hidden plan" : undefined}
            />
          ))}
          {error?.field("planIds") && <p className="text-xs font-medium text-stop">{error.field("planIds")}</p>}
        </fieldset>
      )}

      <BusinessPicker label="Forced on for businesses" product={feature.product} value={businessesOn} onChange={setBusinessesOn} error={error?.field("businessesOn")} />
      <BusinessPicker label="Forced off for businesses" product={feature.product} value={businessesOff} onChange={setBusinessesOff} error={error?.field("businessesOff")} />
      {feature.gateKey ? (
        <p className="rounded-control border border-line px-3 py-2 text-xs text-muted">
          No user overrides: this feature is switched by the plan limit {feature.gateKey}, which belongs to the whole business. Force it on
          or off per business above.
          {(usersOn.length > 0 || usersOff.length > 0) && " Saving clears the user overrides saved earlier."}
        </p>
      ) : (
        <>
          <UserPicker label="Forced on for users" value={usersOn} onChange={setUsersOn} error={error?.field("usersOn")} />
          <UserPicker label="Forced off for users" value={usersOff} onChange={setUsersOff} error={error?.field("usersOff")} />
        </>
      )}

      <Textarea label="Note (why)" value={note} onChange={(e) => setNote(e.target.value)} rows={2} maxLength={300} error={error?.field("note")} />
      <FormErrors error={error} fields={FIELDS} />
      <div className="flex justify-end gap-2 border-t border-line pt-4">
        <Button type="submit" loading={busy}>
          Save feature
        </Button>
      </div>
    </form>
  );
}

function PickedList<T extends { id: string; name: string }>({ items, sub, onRemove }: { items: T[]; sub: (x: T) => string; onRemove: (id: string) => void }) {
  if (items.length === 0) return null;
  return (
    <ul className="space-y-1">
      {items.map((x) => (
        <li key={x.id} className="flex items-center justify-between gap-2 text-sm">
          <span className="min-w-0 truncate">
            {x.name || <Mono>{x.id}</Mono>} <span className="text-xs text-muted">{sub(x)}</span>
          </span>
          <Button variant="secondary" onClick={() => onRemove(x.id)}>
            Remove
          </Button>
        </li>
      ))}
    </ul>
  );
}

function BusinessPicker({
  label,
  product,
  value,
  onChange,
  error,
}: {
  label: string;
  product: string;
  value: FeatureBusinessRef[];
  onChange: (v: FeatureBusinessRef[]) => void;
  error?: string;
}) {
  const [search, setSearch] = useState("");
  const query = search.trim();
  const found = useApi<Paged<BusinessRow>>(
    query.length >= 2 ? `/api/platform/businesses${qs({ q: query, product: product === "platform" ? undefined : product, pageSize: 8 })}` : null,
  );
  return (
    <div className="space-y-2">
      <Input label={label} value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search businesses by name" error={error} />
      {query.length >= 2 && found.data && (
        <ul className="divide-y divide-line rounded-control border border-line">
          {found.data.items.length === 0 && <li className="px-3 py-2 text-sm text-muted">No business matches.</li>}
          {found.data.items.map((b) => (
            <li key={b.id} className="flex items-center justify-between gap-2 px-3 py-2 text-sm">
              <span>
                {b.name} <ProductChip product={b.product} />
              </span>
              <Button
                variant="secondary"
                disabled={value.some((x) => x.id === b.id)}
                onClick={() => onChange([...value, { id: b.id, name: b.name, product: b.product }])}
              >
                Add
              </Button>
            </li>
          ))}
        </ul>
      )}
      <PickedList items={value} sub={(b) => productName(b.product)} onRemove={(id) => onChange(value.filter((x) => x.id !== id))} />
    </div>
  );
}

function UserPicker({ label, value, onChange, error }: { label: string; value: FeatureUserRef[]; onChange: (v: FeatureUserRef[]) => void; error?: string }) {
  const [search, setSearch] = useState("");
  const query = search.trim();
  const found = useApi<UserRow[]>(query.length >= 2 ? `/api/platform/users${qs({ q: query })}` : null);
  return (
    <div className="space-y-2">
      <Input label={label} value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search users by name or email" error={error} />
      {query.length >= 2 && found.data && (
        <ul className="divide-y divide-line rounded-control border border-line">
          {found.data.length === 0 && <li className="px-3 py-2 text-sm text-muted">No user matches.</li>}
          {found.data.slice(0, 8).map((u) => (
            <li key={u.id} className="flex items-center justify-between gap-2 px-3 py-2 text-sm">
              <span className="min-w-0 truncate">
                {u.name} <span className="text-xs text-muted">{u.email}</span>
              </span>
              <Button variant="secondary" disabled={value.some((x) => x.id === u.id)} onClick={() => onChange([...value, { id: u.id, name: u.name, email: u.email }])}>
                Add
              </Button>
            </li>
          ))}
        </ul>
      )}
      <PickedList items={value} sub={(u) => u.email} onRemove={(id) => onChange(value.filter((x) => x.id !== id))} />
    </div>
  );
}

/** "Why is this on or off?": every feature as one business (and, optionally, one of its people) has it, with the reason. */
function WhyPanel() {
  const [search, setSearch] = useState("");
  const [business, setBusiness] = useState<FeatureBusinessRef | null>(null);
  const [userId, setUserId] = useState("");
  const [onlyOff, setOnlyOff] = useState(false);
  const query = search.trim();
  const found = useApi<Paged<BusinessRow>>(!business && query.length >= 2 ? `/api/platform/businesses${qs({ q: query, pageSize: 8 })}` : null);
  const effective = useApi<EffectiveFeaturesDto>(business ? `/api/platform/features/effective${qs({ businessId: business.id, userId: userId || undefined })}` : null);
  const rows = (effective.data?.features ?? []).filter((f) => !onlyOff || f.state !== "On");

  return (
    <Panel title="Why is a feature on or off?" className="mb-4">
      {!business ? (
        <div className="space-y-2">
          <Input label="Business" value={search} onChange={(e) => setSearch(e.target.value)} placeholder="Search businesses by name" className="max-w-md" />
          {query.length >= 2 && found.data && (
            <ul className="max-w-md divide-y divide-line rounded-control border border-line">
              {found.data.items.length === 0 && <li className="px-3 py-2 text-sm text-muted">No business matches.</li>}
              {found.data.items.map((b) => (
                <li key={b.id} className="flex items-center justify-between gap-2 px-3 py-2 text-sm">
                  <span>
                    {b.name} <ProductChip product={b.product} />
                  </span>
                  <Button variant="secondary" onClick={() => setBusiness({ id: b.id, name: b.name, product: b.product })}>
                    Choose
                  </Button>
                </li>
              ))}
            </ul>
          )}
        </div>
      ) : (
        <div className="space-y-3">
          <div className="flex flex-wrap items-end gap-3">
            <p className="text-sm">
              <span className="font-medium">{business.name}</span> <ProductChip product={business.product} />
              {effective.data && <span className="block text-xs text-muted">On the {effective.data.plan.name} plan</span>}
            </p>
            <Select label="As" value={userId} onChange={(e) => setUserId(e.target.value)} className="w-64">
              <option value="">The business (no one person)</option>
              {(effective.data?.members ?? []).map((m) => (
                <option key={m.userId} value={m.userId}>
                  {m.name} ({m.role})
                </option>
              ))}
            </Select>
            <Checkbox checked={onlyOff} onChange={setOnlyOff} label="Only what is off" />
            <Button
              variant="secondary"
              onClick={() => {
                setBusiness(null);
                setUserId("");
              }}
            >
              Another business
            </Button>
          </div>
          {effective.error && <ErrorPanel error={effective.error} onRetry={effective.reload} />}
          {!effective.data && !effective.error && <Loading />}
          {effective.data && (
            <TableScroll label="Effective features">
              <table className="data-table min-w-[720px]">
                <thead>
                  <tr>
                    <th>Feature</th>
                    <th>State</th>
                    <th>Why</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((f) => (
                    <tr key={f.key}>
                      <td>
                        {f.name} <Mono className="text-xs">{f.key}</Mono>
                      </td>
                      <td>
                        <StatusBadge tone={STATE_TONE[f.state]}>{STATE_LABEL[f.state]}</StatusBadge>
                      </td>
                      <td className="text-sm">{f.explanation}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </TableScroll>
          )}
        </div>
      )}
    </Panel>
  );
}
