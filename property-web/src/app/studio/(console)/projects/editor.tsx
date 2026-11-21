"use client";

import { useRouter } from "next/navigation";
import { useState, type ReactNode } from "react";
import { api, asList, toApiError, type ApiError } from "@/lib/api";
import { groupDigits, toMajorInput, toMinor } from "@/lib/money";
import { useCan } from "@/lib/permissions";
import { useApi } from "@/lib/use-api";
import type {
  AgentProfileDto,
  PhaseDto,
  PhaseStatus,
  ProjectStage,
  ProjectStatus,
  SaveProjectRequest,
  StudioProjectDto,
} from "@/lib/types";
import { PlusIcon, TrashIcon } from "@/components/icons";
import { ApiErrorView, Button, Card, Input, Notice, Select, Textarea } from "@/components/ui";
import { LocationStep, type LocationValue } from "../listings/location-step";

export const STAGES: { value: ProjectStage; label: string }[] = [
  { value: "OffPlan", label: "Off-plan" },
  { value: "UnderConstruction", label: "Under construction" },
  { value: "Completed", label: "Completed" },
  { value: "SoldOut", label: "Sold out" },
];

const PHASE_STATUSES: { value: PhaseStatus; label: string }[] = [
  { value: "Planned", label: "Planned" },
  { value: "UnderConstruction", label: "Under construction" },
  { value: "Completed", label: "Completed" },
];

export const PROJECT_STATUS: Record<ProjectStatus, { label: string; tone: "neutral" | "seal" | "ochre" | "brick" }> = {
  Draft: { label: "Draft", tone: "neutral" },
  Pending: { label: "Pending review", tone: "ochre" },
  Active: { label: "Live", tone: "seal" },
  Rejected: { label: "Rejected", tone: "brick" },
  Hidden: { label: "Hidden", tone: "brick" },
};

interface HouseRow {
  name: string;
  bedrooms: string;
  sizeSqm: string;
  price: string;
  unitsAvailable: string;
}
interface PlanRow {
  name: string;
  depositPercent: string;
  months: string;
  note: string;
}
interface PhaseRow {
  name: string;
  status: PhaseStatus;
  completion: string;
  description: string;
}
interface Form {
  name: string;
  description: string;
  stage: ProjectStage;
  location: LocationValue;
  phases: PhaseRow[];
  houseTypes: HouseRow[];
  paymentPlans: PlanRow[];
  agentProfileId: string;
}

function fromProject(p: StudioProjectDto | null): Form {
  return {
    name: p?.name ?? "",
    description: p?.description ?? "",
    stage: p?.stage ?? "OffPlan",
    location: { locationId: p?.locationId ?? "", address: p?.address ?? "", lat: p?.lat ?? null, lng: p?.lng ?? null },
    phases: (p?.phases ?? []).map((x: PhaseDto) => ({ name: x.name, status: x.status, completion: x.completion ?? "", description: x.description ?? "" })),
    houseTypes: (p?.houseTypes ?? []).map((h) => ({
      name: h.name,
      bedrooms: String(h.bedrooms),
      sizeSqm: h.sizeSqm ? String(h.sizeSqm) : "",
      price: groupDigits(toMajorInput(h.priceMinor)),
      unitsAvailable: h.unitsAvailable != null ? String(h.unitsAvailable) : "",
    })),
    paymentPlans: (p?.paymentPlans ?? []).map((x) => ({ name: x.name, depositPercent: String(x.depositPercent), months: String(x.months), note: x.note ?? "" })),
    agentProfileId: p?.agentProfileId ?? "",
  };
}

const int = (s: string) => (s.trim() === "" ? null : Number.parseInt(s, 10));

function toRequest(f: Form): SaveProjectRequest {
  return {
    name: f.name.trim(),
    description: f.description.trim() || null,
    locationId: f.location.locationId,
    address: f.location.address.trim() || null,
    lat: f.location.lat,
    lng: f.location.lng,
    stage: f.stage,
    phases: f.phases.map((p) => ({ name: p.name.trim(), status: p.status, completion: p.completion.trim() || null, description: p.description.trim() || null })),
    houseTypes: f.houseTypes.map((h) => ({
      name: h.name.trim(),
      bedrooms: int(h.bedrooms) ?? 0,
      sizeSqm: int(h.sizeSqm),
      priceMinor: toMinor(h.price) ?? 0,
      unitsAvailable: int(h.unitsAvailable),
    })),
    paymentPlans: f.paymentPlans.map((p) => ({ name: p.name.trim(), depositPercent: int(p.depositPercent) ?? 0, months: int(p.months) ?? 0, note: p.note.trim() || null })),
    agentProfileId: f.agentProfileId || null,
  };
}

function Rows<T>({
  title,
  hint,
  rows,
  onChange,
  blank,
  addLabel,
  render,
}: {
  title: string;
  hint: string;
  rows: T[];
  onChange: (rows: T[]) => void;
  blank: T;
  addLabel: string;
  render: (row: T, set: (patch: Partial<T>) => void, i: number) => ReactNode;
}) {
  return (
    <fieldset className="space-y-3">
      <legend className="font-semibold text-asphalt">{title}</legend>
      <p className="text-sm text-muted">{hint}</p>
      {rows.map((row, i) => (
        <div key={i} className="rounded-panel border border-line bg-surface p-3">
          <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">{render(row, (patch) => onChange(rows.map((r, j) => (j === i ? { ...r, ...patch } : r))), i)}</div>
          <Button variant="ghost" className="mt-2" onClick={() => onChange(rows.filter((_, j) => j !== i))} aria-label={`Remove row ${i + 1}`}>
            <TrashIcon className="h-4 w-4" /> Remove
          </Button>
        </div>
      ))}
      <Button variant="secondary" onClick={() => onChange([...rows, { ...blank }])}>
        <PlusIcon className="h-4 w-4" /> {addLabel}
      </Button>
    </fieldset>
  );
}

/** The project form: details, area and pin, phases, house types and payment plans. Creates (POST) or saves (PUT). */
export function ProjectEditor({ project, onProject }: { project: StudioProjectDto | null; onProject?: (p: StudioProjectDto) => void }) {
  const router = useRouter();
  const canEdit = useCan("listings.edit");
  const [form, setForm] = useState<Form>(() => fromProject(project));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [saved, setSaved] = useState(false);
  const agents = useApi<AgentProfileDto[]>("/api/property/profile/agents");
  const agentList = asList(agents.data);
  const set = (patch: Partial<Form>) => {
    setSaved(false);
    setForm((f) => ({ ...f, ...patch }));
  };
  const fe = (name: string) => error?.field(name);
  const rowError = (prefix: string, i: number) =>
    error?.errors ? Object.entries(error.errors).find(([k]) => k.toLowerCase().startsWith(`${prefix}[${i}]`.toLowerCase()))?.[1]?.[0] : undefined;

  async function save() {
    setBusy(true);
    setError(null);
    setSaved(false);
    try {
      const body = toRequest(form);
      if (project) {
        onProject?.(await api<StudioProjectDto>(`/api/property/projects/${project.id}`, { method: "PUT", body }));
        setSaved(true);
      } else {
        const created = await api<StudioProjectDto>("/api/property/projects", { method: "POST", body });
        router.replace(`/studio/projects/${created.id}`);
      }
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form
      className="space-y-6"
      onSubmit={(e) => {
        e.preventDefault();
        void save();
      }}
    >
      <Card className="space-y-4">
        <Input label="Project name" value={form.name} onChange={(e) => set({ name: e.target.value })} error={fe("name")} placeholder="e.g. Palm Grove Estate" required maxLength={120} />
        <Textarea
          label="Description"
          rows={6}
          value={form.description}
          onChange={(e) => set({ description: e.target.value })}
          error={fe("description")}
          hint="The estate, its facilities, title documents and what buyers get."
          maxLength={8000}
        />
        <div className="grid gap-4 sm:grid-cols-2">
          <Select label="Stage" value={form.stage} onChange={(e) => set({ stage: e.target.value as ProjectStage })} error={fe("stage")}>
            {STAGES.map((s) => (
              <option key={s.value} value={s.value}>
                {s.label}
              </option>
            ))}
          </Select>
          {agentList.length > 1 && (
            <Select label="Agent for enquiries" value={form.agentProfileId} onChange={(e) => set({ agentProfileId: e.target.value })} error={fe("agentProfileId")}>
              <option value="">Me</option>
              {agentList.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.displayName}
                </option>
              ))}
            </Select>
          )}
        </div>
      </Card>

      <Card>
        <h2 className="mb-3 font-semibold text-asphalt">Location</h2>
        <LocationStep
          value={form.location}
          onChange={(patch) => set({ location: { ...form.location, ...patch } })}
          errors={{ locationId: fe("locationId"), lat: fe("lat") ?? fe("lng"), address: fe("address") }}
        />
      </Card>

      <Card>
        <Rows<HouseRow>
          title="House types"
          hint="Each type with its price. The lowest price shows as the project's “from” price."
          rows={form.houseTypes}
          onChange={(houseTypes) => set({ houseTypes })}
          blank={{ name: "", bedrooms: "", sizeSqm: "", price: "", unitsAvailable: "" }}
          addLabel="Add a house type"
          render={(h, setRow, i) => (
            <>
              <Input label="Name" value={h.name} onChange={(e) => setRow({ name: e.target.value })} placeholder="4-bed terrace" error={rowError("houseTypes", i)} />
              <Input label="Bedrooms" inputMode="numeric" value={h.bedrooms} onChange={(e) => setRow({ bedrooms: e.target.value.replace(/\D/g, "") })} />
              <Input label="Size (m², optional)" inputMode="numeric" value={h.sizeSqm} onChange={(e) => setRow({ sizeSqm: e.target.value.replace(/\D/g, "") })} />
              <Input label="Price (₦)" inputMode="numeric" value={h.price} onChange={(e) => setRow({ price: groupDigits(e.target.value) })} />
              <Input label="Units left (optional)" inputMode="numeric" value={h.unitsAvailable} onChange={(e) => setRow({ unitsAvailable: e.target.value.replace(/\D/g, "") })} />
            </>
          )}
        />
      </Card>

      <Card>
        <Rows<PlanRow>
          title="Payment plans"
          hint="Deposit as a percentage, then the months to pay the balance. Use 100% and 0 months for outright payment."
          rows={form.paymentPlans}
          onChange={(paymentPlans) => set({ paymentPlans })}
          blank={{ name: "", depositPercent: "", months: "", note: "" }}
          addLabel="Add a payment plan"
          render={(p, setRow, i) => (
            <>
              <Input label="Name" value={p.name} onChange={(e) => setRow({ name: e.target.value })} placeholder="18 months" error={rowError("paymentPlans", i)} />
              <Input label="Deposit (%)" inputMode="numeric" value={p.depositPercent} onChange={(e) => setRow({ depositPercent: e.target.value.replace(/\D/g, "") })} />
              <Input label="Months" inputMode="numeric" value={p.months} onChange={(e) => setRow({ months: e.target.value.replace(/\D/g, "") })} />
              <Input label="Note (optional)" value={p.note} onChange={(e) => setRow({ note: e.target.value })} maxLength={200} />
            </>
          )}
        />
      </Card>

      <Card>
        <Rows<PhaseRow>
          title="Phases"
          hint="Where each phase of the estate stands."
          rows={form.phases}
          onChange={(phases) => set({ phases })}
          blank={{ name: "", status: "Planned", completion: "", description: "" }}
          addLabel="Add a phase"
          render={(p, setRow, i) => (
            <>
              <Input label="Name" value={p.name} onChange={(e) => setRow({ name: e.target.value })} placeholder="Phase 1" error={rowError("phases", i)} />
              <Select label="Status" value={p.status} onChange={(e) => setRow({ status: e.target.value as PhaseStatus })}>
                {PHASE_STATUSES.map((s) => (
                  <option key={s.value} value={s.value}>
                    {s.label}
                  </option>
                ))}
              </Select>
              <Input label="Completion (optional)" value={p.completion} onChange={(e) => setRow({ completion: e.target.value })} placeholder="Q4 2027" maxLength={40} />
              <Input label="Notes (optional)" value={p.description} onChange={(e) => setRow({ description: e.target.value })} maxLength={500} />
            </>
          )}
        />
      </Card>

      {error && <ApiErrorView error={error} plan="Pro" />}
      {saved && <Notice tone="success">Saved.</Notice>}
      {canEdit && (
        <div className="flex justify-end">
          <Button type="submit" loading={busy}>
            {project ? "Save changes" : "Create project"}
          </Button>
        </div>
      )}
    </form>
  );
}
