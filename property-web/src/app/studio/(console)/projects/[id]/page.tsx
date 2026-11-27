"use client";

import { useParams, useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { api, toApiError, upload, type ApiError } from "@/lib/api";
import { useCan } from "@/lib/permissions";
import { useApi } from "@/lib/use-api";
import type { ProjectMediaDto, StudioProjectDto } from "@/lib/types";
import { ArrowDownIcon, ArrowUpIcon, ExternalIcon, FileIcon, TrashIcon, UploadIcon } from "@/components/icons";
import { ApiErrorView, Button, Card, Input, Notice, PageHeader, PageLoader, StatusBadge, buttonClass } from "@/components/ui";
import { PROJECT_STATUS, ProjectEditor } from "../editor";

const PHOTO_TYPES = ["image/jpeg", "image/png", "image/webp"];
const MAX_PHOTO_BYTES = 15 * 1024 * 1024;
const MAX_BROCHURE_BYTES = 20 * 1024 * 1024;

export default function EditProjectPage() {
  const { id } = useParams<{ id: string }>();
  const { data, error, reload, setData } = useApi<StudioProjectDto>(`/api/property/projects/${id}`);

  if (!data) {
    return (
      <div>
        <PageHeader title="Project" back="/studio/projects" />
        {error ? <ApiErrorView error={error} onRetry={reload} /> : <PageLoader />}
      </div>
    );
  }
  return (
    <div className="space-y-6">
      <PageHeader title={data.name || "Untitled project"} back="/studio/projects" />
      <ManagePanel project={data} onProject={setData} />
      <ProjectEditor key={data.id} project={data} onProject={setData} />
      <Gallery project={data} onProject={setData} />
      <Brochure project={data} onProject={setData} />
    </div>
  );
}

/** Status, submit for review, take offline and delete. */
function ManagePanel({ project: p, onProject }: { project: StudioProjectDto; onProject: (p: StudioProjectDto) => void }) {
  const router = useRouter();
  const canEdit = useCan("listings.edit");
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const st = PROJECT_STATUS[p.status] ?? { label: p.status, tone: "neutral" as const };

  async function act(key: string, fn: () => Promise<void>) {
    setBusy(key);
    setError(null);
    setNotice(null);
    try {
      await fn();
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setBusy(null);
    }
  }

  const submit = () =>
    act("submit", async () => {
      const fresh = await api<StudioProjectDto>(`/api/property/projects/${p.id}/submit`, { method: "POST" });
      onProject(fresh);
      setNotice(fresh.status === "Active" ? "Your project page is live." : "Sent for review. A moderator checks new pages from agencies that aren't verified yet.");
    });
  const unpublish = () =>
    act("unpublish", async () => {
      if (!window.confirm(`Take "${p.name}" off the site? It goes back to drafts.`)) return;
      onProject(await api<StudioProjectDto>(`/api/property/projects/${p.id}/unpublish`, { method: "POST" }));
      setNotice("Moved back to drafts.");
    });
  const remove = () =>
    act("delete", async () => {
      if (!window.confirm(`Delete "${p.name}"? Its photos and brochure go too, and linked listings are unlinked. This can't be undone.`)) return;
      await api(`/api/property/projects/${p.id}`, { method: "DELETE" });
      router.replace("/studio/projects");
    });

  return (
    <Card className="space-y-3">
      <div className="flex flex-wrap items-center gap-2">
        <StatusBadge tone={st.tone}>{st.label}</StatusBadge>
        <span className="text-sm text-muted">
          {p.listingCount} linked listing{p.listingCount === 1 ? "" : "s"}. Link a listing to this project from the listing&apos;s basics step.
        </span>
        {p.status === "Active" && p.publicUrl && (
          <a href={p.publicUrl} target="_blank" rel="noopener noreferrer" className="ml-auto inline-flex min-h-11 items-center gap-1.5 text-sm font-semibold text-adire hover:underline">
            <ExternalIcon className="h-4 w-4" /> View on site
          </a>
        )}
      </div>
      {p.status === "Pending" && <Notice tone="warning">Waiting for a moderator. Pages from verified agencies go live straight away.</Notice>}
      {p.moderationNote && (p.status === "Rejected" || p.status === "Hidden") && (
        <Notice tone="error">
          <span className="font-semibold">Moderator note:</span> {p.moderationNote}
        </Notice>
      )}
      {notice && <Notice tone="success">{notice}</Notice>}
      {error && <ApiErrorView error={error} plan="Agency" />}
      {canEdit && (
        <div className="flex flex-wrap gap-2">
          {(p.status === "Draft" || p.status === "Rejected") && (
            <Button loading={busy === "submit"} onClick={submit}>
              {p.status === "Rejected" ? "Submit again" : "Publish"}
            </Button>
          )}
          {(p.status === "Active" || p.status === "Pending") && (
            <Button variant="ghost" loading={busy === "unpublish"} onClick={unpublish}>
              Move to drafts
            </Button>
          )}
          <Button variant="danger" className="sm:ml-auto" loading={busy === "delete"} onClick={remove}>
            Delete
          </Button>
        </div>
      )}
    </Card>
  );
}

/** Progress photos: upload (with an optional caption), reorder with arrows, delete. Polls while any photo is processing. */
function Gallery({ project, onProject }: { project: StudioProjectDto; onProject: (p: StudioProjectDto) => void }) {
  const canEdit = useCan("listings.edit");
  const media = [...(project.media ?? [])].sort((a, b) => a.position - b.position);
  const [caption, setCaption] = useState("");
  const [uploading, setUploading] = useState(false);
  const [error, setError] = useState<ApiError | string | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const onRef = useRef(onProject);
  const processing = media.some((m) => m.status === "Processing");

  useEffect(() => {
    onRef.current = onProject;
  }, [onProject]);

  useEffect(() => {
    if (!processing) return;
    const t = setInterval(() => {
      api<StudioProjectDto>(`/api/property/projects/${project.id}`).then((p) => onRef.current(p), () => {});
    }, 3000);
    return () => clearInterval(t);
  }, [processing, project.id]);

  const refresh = () => api<StudioProjectDto>(`/api/property/projects/${project.id}`).then((p) => onRef.current(p));

  async function addFiles(files: FileList | null) {
    if (!files?.length) return;
    setError(null);
    setUploading(true);
    try {
      for (const file of Array.from(files)) {
        if (!PHOTO_TYPES.includes(file.type)) throw new Error(`"${file.name}": use a JPEG, PNG or WebP photo.`);
        if (file.size > MAX_PHOTO_BYTES) throw new Error(`"${file.name}" is over 15 MB.`);
        await upload<ProjectMediaDto>(`/api/property/projects/${project.id}/media`, file, caption.trim() ? { caption: caption.trim() } : {});
      }
      setCaption("");
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setUploading(false);
      if (fileRef.current) fileRef.current.value = "";
      await refresh().catch(() => {});
    }
  }

  async function reorder(ids: string[]) {
    const before = project;
    onProject({ ...project, media: ids.map((id, i) => ({ ...media.find((m) => m.id === id)!, position: i })) });
    try {
      await api(`/api/property/projects/${project.id}/media/order`, { method: "PUT", body: { ids } });
    } catch (e) {
      onProject(before);
      setError(toApiError(e));
    }
  }

  const move = (id: string, d: number) => {
    const ids = media.map((m) => m.id);
    const i = ids.indexOf(id);
    const j = i + d;
    if (j < 0 || j >= ids.length) return;
    [ids[i], ids[j]] = [ids[j], ids[i]];
    void reorder(ids);
  };

  async function remove(m: ProjectMediaDto) {
    if (!window.confirm("Delete this photo?")) return;
    setError(null);
    try {
      await api(`/api/property/projects/${project.id}/media/${m.id}`, { method: "DELETE" });
      onProject({ ...project, media: (project.media ?? []).filter((x) => x.id !== m.id) });
    } catch (e) {
      setError(toApiError(e));
    }
  }

  return (
    <Card className="space-y-4">
      <div>
        <h2 className="font-semibold text-asphalt">Progress gallery</h2>
        <p className="text-sm text-muted">Site photos as the estate goes up. The first photo is the cover. Photos are resized and watermarked with your name.</p>
      </div>
      {canEdit && (
        <div className="flex flex-col gap-3 sm:flex-row sm:items-end">
          <Input label="Caption (optional)" value={caption} onChange={(e) => setCaption(e.target.value)} maxLength={140} placeholder="Phase 2 roofing, March 2026" className="sm:flex-1" />
          <label className={buttonClass("secondary", uploading ? "pointer-events-none opacity-60" : "")}>
            <UploadIcon className="h-4 w-4" /> {uploading ? "Uploading…" : "Add photos"}
            <input ref={fileRef} type="file" accept={PHOTO_TYPES.join(",")} multiple className="sr-only" onChange={(e) => void addFiles(e.target.files)} disabled={uploading} />
          </label>
        </div>
      )}
      {error && (typeof error === "string" ? <Notice tone="error">{error}</Notice> : <ApiErrorView error={error} />)}
      {media.length === 0 ? (
        <p className="rounded-panel border border-dashed border-slate-300 p-6 text-center text-sm text-muted">No photos yet.</p>
      ) : (
        <ul className="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-4">
          {media.map((m, i) => (
            <li key={m.id} className="overflow-hidden rounded-panel border border-line bg-surface">
              {m.status === "Ready" && m.thumbUrl ? (
                <img src={m.thumbUrl} alt={m.caption ?? `Photo ${i + 1}`} className="aspect-[4/3] w-full object-cover" />
              ) : (
                <div className="flex aspect-[4/3] w-full animate-pulse items-center justify-center bg-plaster-2 p-2 text-center text-xs text-muted">
                  {m.status === "Failed" ? m.error || "Couldn't process this photo." : "Processing…"}
                </div>
              )}
              <div className="space-y-1 p-2 text-xs">
                <p className="truncate text-muted">{m.caption || m.fileName}</p>
                {m.status === "Failed" && <StatusBadge tone="brick">Failed</StatusBadge>}
                {canEdit && (
                  <div className="flex gap-1">
                    <Button variant="ghost" aria-label="Move earlier" disabled={i === 0} onClick={() => move(m.id, -1)}>
                      <ArrowUpIcon className="h-4 w-4" />
                    </Button>
                    <Button variant="ghost" aria-label="Move later" disabled={i === media.length - 1} onClick={() => move(m.id, 1)}>
                      <ArrowDownIcon className="h-4 w-4" />
                    </Button>
                    <Button variant="ghost" aria-label="Delete photo" className="ml-auto" onClick={() => remove(m)}>
                      <TrashIcon className="h-4 w-4" />
                    </Button>
                  </div>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

/** The brochure PDF: public on the project page once the project is live. */
function Brochure({ project, onProject }: { project: StudioProjectDto; onProject: (p: StudioProjectDto) => void }) {
  const canEdit = useCan("listings.edit");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  async function send(file: File | undefined) {
    if (!file) return;
    setError(null);
    if (file.size > MAX_BROCHURE_BYTES) return setError(toApiError(new Error("The brochure can be up to 20 MB.")));
    setBusy(true);
    try {
      onProject(await upload<StudioProjectDto>(`/api/property/projects/${project.id}/brochure`, file));
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setBusy(false);
      if (fileRef.current) fileRef.current.value = "";
    }
  }

  async function remove() {
    if (!window.confirm("Remove the brochure?")) return;
    setBusy(true);
    setError(null);
    try {
      onProject(await api<StudioProjectDto>(`/api/property/projects/${project.id}/brochure`, { method: "DELETE" }));
    } catch (e) {
      setError(toApiError(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card className="space-y-3">
      <div>
        <h2 className="font-semibold text-asphalt">Brochure</h2>
        <p className="text-sm text-muted">A PDF of up to 20 MB. Anyone can download it from the project page once it is live.</p>
      </div>
      {project.brochureUrl ? (
        <p className="flex flex-wrap items-center gap-2 text-sm">
          <FileIcon className="h-4 w-4 text-muted" />
          <a href={project.brochureUrl} target="_blank" rel="noopener noreferrer" className="font-medium text-adire hover:underline">
            {project.brochureFileName || "Brochure.pdf"}
          </a>
        </p>
      ) : (
        <p className="text-sm text-muted">No brochure yet.</p>
      )}
      {error && <ApiErrorView error={error} />}
      {canEdit && (
        <div className="flex flex-wrap gap-2">
          <label className={buttonClass("secondary", busy ? "pointer-events-none opacity-60" : "")}>
            <UploadIcon className="h-4 w-4" /> {project.brochureUrl ? "Replace PDF" : "Upload PDF"}
            <input ref={fileRef} type="file" accept="application/pdf" className="sr-only" onChange={(e) => void send(e.target.files?.[0])} disabled={busy} />
          </label>
          {project.brochureUrl && (
            <Button variant="ghost" loading={busy} onClick={remove}>
              <TrashIcon className="h-4 w-4" /> Remove
            </Button>
          )}
        </div>
      )}
    </Card>
  );
}
