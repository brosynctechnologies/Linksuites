"use client";

import { useState, type FormEvent } from "react";
import { RequireArea } from "@/components/console";
import { ConfirmDialog } from "@/components/confirm";
import { useToast } from "@/components/toast";
import { Button, Checkbox, EmptyState, ErrorPanel, FormErrors, Input, Loading, PageHeader, Panel, Select, TableScroll } from "@/components/ui";
import { api, apiBlob, saveBlob, toApiError, type ApiError } from "@/lib/api";
import { money, num, todayLagos } from "@/lib/format";
import type { ReportDefinition, ReportMeasure, ReportPeriod, ReportResult, ReportsHome, SavedReport } from "@/lib/growth-types";
import { PRODUCTS, productName } from "@/lib/products";
import { useApi } from "@/lib/use-api";

const FIELDS = ["measures", "products", "period", "from", "to", "name"];
const PERIODS: { value: ReportPeriod; label: string; max: string }[] = [
  { value: "day", label: "Day", max: "up to 92 days" },
  { value: "week", label: "Week (from Monday)", max: "up to 53 weeks" },
  { value: "month", label: "Month", max: "up to 3 years" },
];

export default function ReportsPage() {
  return (
    <RequireArea area="money">
      <Reports />
    </RequireArea>
  );
}

function defaultDefinition(): ReportDefinition {
  const today = todayLagos() || new Date().toISOString().slice(0, 10);
  const [y, m] = today.split("-").map(Number);
  const start = new Date(Date.UTC(y, m - 12, 1)).toISOString().slice(0, 10);
  return { measures: ["signups", "payments_amount"], products: [], period: "month", from: start, to: today, byProduct: false };
}

function Reports() {
  const home = useApi<ReportsHome>("/api/platform/reports");
  const toast = useToast();
  const [def, setDef] = useState<ReportDefinition>(defaultDefinition);
  const [result, setResult] = useState<ReportResult | null>(null);
  const [running, setRunning] = useState(false);
  const [exporting, setExporting] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [name, setName] = useState("");
  const [saving, setSaving] = useState(false);
  const [deleting, setDeleting] = useState<SavedReport | null>(null);

  const measures = home.data?.measures ?? [];

  async function run(d: ReportDefinition = def) {
    setRunning(true);
    setError(null);
    try {
      setResult(await api<ReportResult>("/api/platform/reports/run", { body: d }));
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setRunning(false);
    }
  }

  async function exportCsv() {
    setExporting(true);
    setError(null);
    try {
      saveBlob(await apiBlob("/api/platform/reports/run.csv", { method: "POST", body: def }), `report-${def.from}-${def.to}.csv`);
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setExporting(false);
    }
  }

  async function save(e: FormEvent) {
    e.preventDefault();
    setSaving(true);
    setError(null);
    try {
      await api<SavedReport>("/api/platform/reports", { body: { name, definition: def } });
      toast("Report saved");
      setName("");
      home.reload();
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setSaving(false);
    }
  }

  function load(r: SavedReport) {
    setDef(r.definition);
    void run(r.definition);
  }

  function toggle(list: string[], key: string, on: boolean) {
    return on ? [...list, key] : list.filter((k) => k !== key);
  }

  return (
    <>
      <PageHeader
        title="Reports"
        subtitle="Pick measures, a period and dates; see a table and chart, export CSV, and save the report for next time. Amounts are in naira; payments are dated when they were made, as on the Payments page."
      />
      {home.error && <ErrorPanel error={home.error} onRetry={home.reload} className="mb-4" />}
      {!home.data && !home.error && <Loading />}
      {home.data && (
        <div className="grid gap-4 xl:grid-cols-[22rem_1fr]">
          <div className="space-y-4">
            <Panel title="Report">
              <form
                className="space-y-4"
                onSubmit={(e) => {
                  e.preventDefault();
                  void run();
                }}
              >
                <FormErrors error={error} fields={FIELDS} />
                <fieldset>
                  <legend className="text-sm font-medium">Measures</legend>
                  {measures.map((m) => (
                    <Checkbox key={m.key} label={m.label} checked={def.measures.includes(m.key)} onChange={(on) => setDef({ ...def, measures: toggle(def.measures, m.key, on) })} />
                  ))}
                  {error?.field("measures") && <p className="text-xs font-medium text-stop">{error.field("measures")}</p>}
                </fieldset>
                <fieldset>
                  <legend className="text-sm font-medium">Products</legend>
                  <p className="text-xs text-muted">None ticked means every product.</p>
                  <div className="grid grid-cols-2 gap-x-3">
                    {PRODUCTS.map((p) => (
                      <Checkbox key={p.key} label={p.name} checked={def.products.includes(p.key)} onChange={(on) => setDef({ ...def, products: toggle(def.products, p.key, on) })} />
                    ))}
                  </div>
                  <Checkbox label="One row per product" checked={def.byProduct} onChange={(v) => setDef({ ...def, byProduct: v })} />
                </fieldset>
                <Select
                  label="Period"
                  value={def.period}
                  onChange={(e) => setDef({ ...def, period: e.target.value as ReportPeriod })}
                  hint={PERIODS.find((p) => p.value === def.period)?.max}
                  error={error?.field("period")}
                >
                  {PERIODS.map((p) => (
                    <option key={p.value} value={p.value}>
                      {p.label}
                    </option>
                  ))}
                </Select>
                <div className="grid grid-cols-2 gap-3">
                  <Input label="From" type="date" value={def.from} onChange={(e) => setDef({ ...def, from: e.target.value })} error={error?.field("from")} required />
                  <Input label="To" type="date" value={def.to} onChange={(e) => setDef({ ...def, to: e.target.value })} error={error?.field("to")} required />
                </div>
                <div className="flex flex-wrap gap-2">
                  <Button type="submit" loading={running}>
                    Run report
                  </Button>
                  <Button variant="secondary" onClick={exportCsv} loading={exporting}>
                    Export CSV
                  </Button>
                </div>
              </form>
              <form onSubmit={save} className="mt-4 flex items-end gap-2 border-t border-line pt-4">
                <Input label="Save as" value={name} maxLength={80} onChange={(e) => setName(e.target.value)} placeholder="Monthly money" error={error?.field("name")} />
                <Button type="submit" variant="secondary" loading={saving} disabled={!name.trim()}>
                  Save
                </Button>
              </form>
            </Panel>
            <Panel title="Saved reports" flush>
              {home.data.saved.length === 0 ? (
                <p className="p-4 text-sm text-muted">No saved reports yet.</p>
              ) : (
                <ul className="divide-y divide-line">
                  {home.data.saved.map((r) => (
                    <li key={r.id} className="flex items-center justify-between gap-2 px-4 py-2">
                      <button type="button" className="min-w-0 text-left" onClick={() => load(r)}>
                        <span className="block truncate font-medium underline decoration-line underline-offset-2 hover:decoration-graphite">{r.name}</span>
                        <span className="block text-xs text-muted">
                          {r.definition.period}ly, {r.definition.from} to {r.definition.to}
                          {r.createdByName ? `, by ${r.createdByName}` : ""}
                        </span>
                      </button>
                      <Button variant="ghost" onClick={() => setDeleting(r)} aria-label={`Delete ${r.name}`}>
                        Delete
                      </Button>
                    </li>
                  ))}
                </ul>
              )}
            </Panel>
          </div>
          <div className="min-w-0">
            {!result && <EmptyState title="Run a report" text="Choose what to measure, then run it to see the table and chart." />}
            {result && <Result result={result} />}
          </div>
        </div>
      )}
      <ConfirmDialog
        open={!!deleting}
        onClose={() => setDeleting(null)}
        title="Delete this saved report?"
        effect={deleting ? `"${deleting.name}" is removed for everyone. The numbers themselves aren't touched.` : ""}
        confirmLabel="Delete"
        danger
        customer={false}
        onConfirm={async () => {
          await api(`/api/platform/reports/${deleting!.id}`, { method: "DELETE" });
          setDeleting(null);
          toast("Report deleted");
          home.reload();
        }}
      />
    </>
  );
}

function format(m: ReportMeasure, v: number) {
  return m.money ? money(v) : num(v);
}

function Result({ result }: { result: ReportResult }) {
  const [charted, setCharted] = useState(result.measures[0]?.key ?? "");
  const measure = result.measures.find((m) => m.key === charted) ?? result.measures[0];
  const byProduct = result.definition.byProduct;
  return (
    <div className="space-y-4">
      {measure && (
        <Panel
          title="Chart"
          action={
            <Select label="Measure to chart" srLabel value={measure.key} onChange={(e) => setCharted(e.target.value)}>
              {result.measures.map((m) => (
                <option key={m.key} value={m.key}>
                  {m.label}
                </option>
              ))}
            </Select>
          }
        >
          <Chart result={result} measure={measure} />
        </Panel>
      )}
      <Panel flush>
        <TableScroll label="Report">
          <table className="data-table min-w-[640px]">
            <thead>
              <tr>
                <th>Period</th>
                {byProduct && <th>Product</th>}
                {result.measures.map((m) => (
                  <th key={m.key} className="num">
                    {m.label}
                  </th>
                ))}
              </tr>
            </thead>
            <tbody>
              {result.rows.map((r) => (
                <tr key={`${r.period}-${r.product ?? "all"}`}>
                  <td className="tnum">{r.period}</td>
                  {byProduct && <td>{productName(r.product)}</td>}
                  {result.measures.map((m) => (
                    <td key={m.key} className="num">
                      {format(m, r.values[m.key] ?? 0)}
                    </td>
                  ))}
                </tr>
              ))}
            </tbody>
            <tfoot>
              <tr>
                <th>Total</th>
                {byProduct && <th />}
                {result.measures.map((m) => (
                  <th key={m.key} className="num" title={m.key === "active_businesses" ? "At the end of the range" : undefined}>
                    {format(m, result.totals[m.key] ?? 0)}
                  </th>
                ))}
              </tr>
            </tfoot>
          </table>
        </TableScroll>
      </Panel>
    </div>
  );
}

/** One bar per period (all products added together). */
function Chart({ result, measure }: { result: ReportResult; measure: ReportMeasure }) {
  const periods: { label: string; value: number }[] = [];
  for (const r of result.rows) {
    const last = periods[periods.length - 1];
    const v = r.values[measure.key] ?? 0;
    if (last && last.label === r.period) last.value += v;
    else periods.push({ label: r.period, value: v });
  }
  const max = Math.max(1, ...periods.map((p) => p.value));
  const width = 640;
  const height = 200;
  const gap = 4;
  const bar = Math.max(2, (width - gap * (periods.length - 1)) / Math.max(1, periods.length));
  const summary = periods.map((p) => `${p.label}: ${format(measure, p.value)}`).join(", ");
  return (
    <figure>
      <svg viewBox={`0 0 ${width} ${height + 20}`} className="h-auto w-full" role="img" aria-label={`${measure.label} by period. ${summary}`}>
        {periods.map((p, i) => {
          const h = (p.value / max) * height;
          const x = i * (bar + gap);
          return (
            <g key={p.label}>
              <rect x={x} y={height - h} width={bar} height={h} className="fill-graphite">
                <title>{`${p.label}: ${format(measure, p.value)}`}</title>
              </rect>
              {(periods.length <= 16 || i % Math.ceil(periods.length / 12) === 0) && (
                <text x={x + bar / 2} y={height + 14} textAnchor="middle" className="fill-muted text-[10px]">
                  {p.label}
                </text>
              )}
            </g>
          );
        })}
      </svg>
      <figcaption className="mt-1 text-xs text-muted">
        Highest: {format(measure, Math.max(0, ...periods.map((p) => p.value)))}
      </figcaption>
    </figure>
  );
}
