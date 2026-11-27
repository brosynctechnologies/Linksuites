"use client";

import { useState, type FormEvent } from "react";
import { api, downloadFile } from "@/lib/api";
import { formatStamp } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { useCan } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import type { PayLineDto, PayrollRunDetailDto, PayrollRunDto, StaffSalaryDto } from "@/lib/types/operations";
import {
  ApiErrorView,
  Badge,
  Button,
  Card,
  EmptyState,
  ErrorBox,
  Input,
  Modal,
  NoAccess,
  PageHeader,
  PageLoader,
  RuledSheet,
  Segmented,
  Select,
  ruledRowClass,
} from "@/components/ui";
import { money, nairaInput, parseNaira } from "../fees/fees-shared";

type View = "runs" | "salaries";

const MONTHS = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

/** Payroll: salaries, monthly runs, payslips and the bank schedule. The proprietor and the bursar only. */
export default function PayrollPage() {
  const allowed = useCan("payroll.manage");
  const [view, setView] = useState<View>("runs");
  if (!allowed) return <NoAccess text="Payroll is for the proprietor and the bursar. Your own payslips are under My payslips." />;
  return (
    <div className="min-w-0 space-y-4">
      <PageHeader title="Payroll" subtitle="Set each person's pay, run payroll each month, then download payslips and the bank schedule. Only you and the bursar see this." />
      <Segmented
        label="Payroll"
        className="max-w-sm"
        value={view}
        onChange={setView}
        items={[
          { value: "runs", label: "Monthly runs" },
          { value: "salaries", label: "Salaries" },
        ]}
      />
      {view === "runs" ? <Runs /> : <Salaries />}
    </div>
  );
}

// ---------- Runs ----------

function Runs() {
  const runs = useApi<PayrollRunDto[]>("/api/school/payroll/runs");
  const [open, setOpen] = useState<string | null>(null);
  const now = new Date();
  const [year, setYear] = useState(String(now.getFullYear()));
  const [month, setMonth] = useState(String(now.getMonth() + 1));
  const action = useAction();

  async function start(e: FormEvent) {
    e.preventDefault();
    const done = await action.run(() => api<PayrollRunDetailDto>("/api/school/payroll/runs", { method: "POST", body: { year: Number(year), month: Number(month) } }));
    if (done.ok) {
      runs.reload();
      setOpen(done.data.id);
    }
  }

  return (
    <div className="space-y-4">
      <Card>
        <form onSubmit={start} className="flex flex-wrap items-end gap-2">
          <Select label="Month" value={month} onChange={(e) => setMonth(e.target.value)} className="w-40">
            {MONTHS.map((m, i) => (
              <option key={m} value={i + 1}>
                {m}
              </option>
            ))}
          </Select>
          <Input label="Year" type="number" value={year} onChange={(e) => setYear(e.target.value)} className="w-28" />
          <Button type="submit" loading={action.busy}>
            Start a run
          </Button>
        </form>
        <ErrorBox error={action.error} />
      </Card>
      {runs.error && <ApiErrorView error={runs.error} onRetry={runs.reload} />}
      {!runs.data && !runs.error && <PageLoader />}
      {runs.data && runs.data.length === 0 && <EmptyState title="No payroll runs yet" text="Set salaries first, then start a run for the month." />}
      {runs.data && runs.data.length > 0 && (
        <RuledSheet label="Payroll runs" template="minmax(0,1fr) 9rem 9rem auto" head={[{ label: "Month" }, { label: "Gross", align: "right" }, { label: "Net pay", align: "right" }, { label: "" }]}>
          {runs.data.map((r) => (
            <li key={r.id} className={ruledRowClass}>
              <span className="min-w-0">
                <span className="flex flex-wrap items-center gap-2 font-bold text-ink">
                  {r.label} <Badge tone={r.status === "Finalised" ? "pass" : "crest"}>{r.status === "Finalised" ? "Finalised" : "Draft"}</Badge>
                </span>
                <span className="block text-xs text-muted">
                  {r.staff} {r.staff === 1 ? "person" : "people"}
                  {r.finalisedAt ? `, finalised ${formatStamp(r.finalisedAt)}` : ""}
                </span>
              </span>
              <span className="tnum hidden text-right text-sm md:block">{money(r.grossMinor)}</span>
              <span className="tnum text-sm md:text-right">{money(r.netMinor)}</span>
              <span className="flex justify-end">
                <Button variant="secondary" className="px-3" onClick={() => setOpen(r.id)}>
                  Open
                </Button>
              </span>
            </li>
          ))}
        </RuledSheet>
      )}
      {open && (
        <RunDialog
          id={open}
          onClose={() => {
            setOpen(null);
            runs.reload();
          }}
        />
      )}
    </div>
  );
}

function RunDialog({ id, onClose }: { id: string; onClose: () => void }) {
  const run = useApi<PayrollRunDetailDto>(`/api/school/payroll/runs/${id}`);
  const action = useAction();
  const r = run.data;
  const draft = r?.status === "Draft";

  async function act(path: string, method: "POST" | "DELETE", confirmText?: string) {
    if (confirmText && !window.confirm(confirmText)) return;
    const done = await action.run(() => api<PayrollRunDetailDto | undefined>(path, { method }));
    if (!done.ok) return;
    if (method === "DELETE") onClose();
    else if (done.data) run.setData(done.data);
  }

  return (
    <Modal open title={r ? `Payroll for ${r.label}` : "Payroll"} onClose={onClose} wide>
      <div className="space-y-4">
        {run.error && <ApiErrorView error={run.error} onRetry={run.reload} />}
        {!r && !run.error && <PageLoader />}
        {r && (
          <>
            <p className="tnum text-sm">
              {r.staff} {r.staff === 1 ? "person" : "people"}. Gross {money(r.grossMinor)}, deductions {money(r.deductionsMinor)}, net pay <span className="font-bold">{money(r.netMinor)}</span>.
            </p>
            {draft ? (
              <p className="text-sm text-muted">A draft. Refresh it after changing salaries. Finalising locks it, records the gross as a Payroll expense, and lets staff see their payslips.</p>
            ) : (
              <p className="text-sm text-muted">Finalised {formatStamp(r.finalisedAt)}. It can&apos;t change. The gross is in your expenses as Payroll.</p>
            )}
            <ErrorBox error={action.error} />
            <div className="flex flex-wrap gap-2">
              {draft && (
                <>
                  <Button variant="secondary" loading={action.busy} onClick={() => act(`/api/school/payroll/runs/${id}/refresh`, "POST")}>
                    Refresh from salaries
                  </Button>
                  <Button
                    loading={action.busy}
                    onClick={() => act(`/api/school/payroll/runs/${id}/finalise`, "POST", `Finalise payroll for ${r.label}? It can't be changed afterwards.`)}
                  >
                    Finalise
                  </Button>
                  <Button variant="danger" loading={action.busy} onClick={() => act(`/api/school/payroll/runs/${id}`, "DELETE", "Delete this draft run?")}>
                    Delete draft
                  </Button>
                </>
              )}
              {!draft && (
                <Button
                  variant="secondary"
                  loading={action.busy}
                  onClick={() => action.run(() => downloadFile(`/api/school/payroll/runs/${id}/bank-schedule.csv`, `bank-schedule-${r.year}-${String(r.month).padStart(2, "0")}.csv`))}
                >
                  Download bank schedule (CSV)
                </Button>
              )}
            </div>
            <RuledSheet label="Payslips" template="minmax(0,1fr) 8rem 8rem auto" head={[{ label: "Staff" }, { label: "Gross", align: "right" }, { label: "Net", align: "right" }, { label: "" }]}>
              {r.payslips.map((p) => (
                <li key={p.id} className={ruledRowClass}>
                  <span className="min-w-0">
                    <span className="block font-bold break-words text-ink">{p.name}</span>
                    <span className="block text-xs text-muted">
                      {p.jobTitle}
                      {p.accountNumber ? `, ${p.bankName ?? "bank"} ${p.accountNumber}` : ", no bank account yet"}
                    </span>
                  </span>
                  <span className="tnum hidden text-right text-sm md:block">{money(p.grossMinor)}</span>
                  <span className="tnum text-sm md:text-right">{money(p.netMinor)}</span>
                  <span className="flex justify-end">
                    <Button variant="ghost" className="px-2.5" onClick={() => action.run(() => downloadFile(`/api/school/payroll/payslips/${p.id}.pdf`, `payslip-${p.name}-${r.year}-${r.month}.pdf`))}>
                      Payslip
                    </Button>
                  </span>
                </li>
              ))}
            </RuledSheet>
          </>
        )}
      </div>
    </Modal>
  );
}

// ---------- Salaries ----------

function Salaries() {
  const salaries = useApi<StaffSalaryDto[]>("/api/school/payroll/salaries");
  const [editing, setEditing] = useState<StaffSalaryDto | null>(null);
  return (
    <div className="space-y-4">
      {salaries.error && <ApiErrorView error={salaries.error} onRetry={salaries.reload} />}
      {!salaries.data && !salaries.error && <PageLoader />}
      {salaries.data && (
        <RuledSheet label="Salaries" template="minmax(0,1fr) 9rem 9rem auto" head={[{ label: "Staff" }, { label: "Gross a month", align: "right" }, { label: "Net", align: "right" }, { label: "" }]}>
          {salaries.data.map((s) => (
            <li key={s.staffId} className={ruledRowClass}>
              <span className="min-w-0">
                <span className="block font-bold break-words text-ink">{s.name}</span>
                <span className="block text-xs text-muted">
                  {s.jobTitle}
                  {s.staffNo ? `, ${s.staffNo}` : ""}
                </span>
              </span>
              <span className="tnum hidden text-right text-sm md:block">{s.hasSalary ? money(s.grossMinor) : "Not on payroll"}</span>
              <span className="tnum text-sm md:text-right">{s.hasSalary ? money(s.netMinor) : ""}</span>
              <span className="flex justify-end">
                <Button variant="ghost" className="px-2.5" onClick={() => setEditing(s)}>
                  {s.hasSalary ? "Edit" : "Set pay"}
                </Button>
              </span>
            </li>
          ))}
        </RuledSheet>
      )}
      {editing && (
        <SalaryDialog
          salary={editing}
          onClose={() => setEditing(null)}
          onDone={() => {
            setEditing(null);
            salaries.reload();
          }}
        />
      )}
    </div>
  );
}

interface LineRow {
  name: string;
  amount: string;
}

const toRows = (lines: PayLineDto[]): LineRow[] => lines.map((l) => ({ name: l.name, amount: nairaInput(l.amountMinor) }));

function SalaryDialog({ salary, onClose, onDone }: { salary: StaffSalaryDto; onClose: () => void; onDone: () => void }) {
  const [basic, setBasic] = useState(salary.hasSalary ? nairaInput(salary.basicMinor) : "");
  const [allowances, setAllowances] = useState<LineRow[]>(toRows(salary.allowances));
  const [deductions, setDeductions] = useState<LineRow[]>(toRows(salary.deductions));
  const [bankName, setBankName] = useState(salary.bankName ?? "");
  const [accountNumber, setAccountNumber] = useState(salary.accountNumber ?? "");
  const [accountName, setAccountName] = useState(salary.accountName ?? "");
  const [problem, setProblem] = useState<string | null>(null);
  const { busy, error, run } = useAction();

  function parseRows(rows: LineRow[]): PayLineDto[] | null {
    const out: PayLineDto[] = [];
    for (const r of rows) {
      if (!r.name.trim() && !r.amount.trim()) continue;
      const minor = parseNaira(r.amount);
      if (minor === null) return null;
      out.push({ name: r.name.trim(), amountMinor: minor });
    }
    return out;
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    setProblem(null);
    const basicMinor = basic.trim() === "" || basic.trim() === "0" ? 0 : parseNaira(basic);
    const a = parseRows(allowances);
    const d = parseRows(deductions);
    if (basicMinor === null || a === null || d === null) {
      setProblem("Enter every amount in naira, such as 85000.");
      return;
    }
    const body = { basicMinor, allowances: a, deductions: d, bankName, accountNumber, accountName };
    if ((await run(() => api(`/api/school/payroll/salaries/${salary.staffId}`, { method: "PUT", body }))).ok) onDone();
  }

  async function remove() {
    if (!window.confirm(`Take ${salary.name} off payroll? Finalised payslips stay.`)) return;
    if ((await run(() => api(`/api/school/payroll/salaries/${salary.staffId}`, { method: "DELETE" }))).ok) onDone();
  }

  const fields = ["basicMinor", "allowances", "deductions", "bankName", "accountNumber", "accountName"];
  return (
    <Modal open title={`Pay for ${salary.name}`} onClose={onClose} wide>
      <form onSubmit={submit} className="space-y-4">
        <Input label="Basic pay a month (₦)" inputMode="decimal" value={basic} onChange={(e) => setBasic(e.target.value)} error={problem ?? error?.field("basicMinor")} />
        <PayLines legend="Allowances" rows={allowances} setRows={setAllowances} error={error?.field("allowances")} hint="Such as Housing or Transport" />
        <PayLines legend="Deductions" rows={deductions} setRows={setDeductions} error={error?.field("deductions")} hint="Such as PAYE tax or Pension" />
        <div className="grid gap-4 sm:grid-cols-3">
          <Input label="Bank" value={bankName} onChange={(e) => setBankName(e.target.value)} error={error?.field("bankName")} />
          <Input label="Account number" inputMode="numeric" value={accountNumber} onChange={(e) => setAccountNumber(e.target.value)} error={error?.field("accountNumber")} />
          <Input label="Account name" value={accountName} onChange={(e) => setAccountName(e.target.value)} error={error?.field("accountName")} />
        </div>
        <ErrorBox error={error && !fields.some((f) => error.field(f)) ? error : null} />
        <div className="flex flex-wrap justify-between gap-2">
          {salary.hasSalary ? (
            <Button variant="danger" onClick={remove}>
              Take off payroll
            </Button>
          ) : (
            <span />
          )}
          <div className="flex gap-2">
            <Button variant="secondary" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={busy}>
              Save
            </Button>
          </div>
        </div>
      </form>
    </Modal>
  );
}

function PayLines({ legend, rows, setRows, error, hint }: { legend: string; rows: LineRow[]; setRows: (r: LineRow[]) => void; error?: string; hint: string }) {
  return (
    <fieldset className="space-y-2">
      <legend className="text-sm font-bold text-ink">{legend}</legend>
      {rows.length === 0 && <p className="text-sm text-muted">None.</p>}
      {rows.map((r, i) => (
        <div key={i} className="grid grid-cols-[minmax(0,1fr)_9rem_auto] items-end gap-2">
          <Input label={`${legend} name ${i + 1}`} srLabel placeholder={hint} value={r.name} onChange={(e) => setRows(rows.map((x, j) => (j === i ? { ...x, name: e.target.value } : x)))} />
          <Input label={`${legend} amount ${i + 1} (₦)`} srLabel inputMode="decimal" placeholder="₦" value={r.amount} onChange={(e) => setRows(rows.map((x, j) => (j === i ? { ...x, amount: e.target.value } : x)))} />
          <Button variant="ghost" className="px-2.5" onClick={() => setRows(rows.filter((_, j) => j !== i))}>
            Remove
          </Button>
        </div>
      ))}
      {error && <p className="text-sm text-brick">{error}</p>}
      <Button variant="secondary" onClick={() => setRows([...rows, { name: "", amount: "" }])}>
        Add {legend === "Allowances" ? "an allowance" : "a deduction"}
      </Button>
    </fieldset>
  );
}
