"use client";

import Link from "next/link";
import { useParams, useRouter } from "next/navigation";
import { useEffect, useState, type FormEvent } from "react";
import { RequireArea } from "@/components/console";
import { useToast } from "@/components/toast";
import { Button, ErrorPanel, FormErrors, Input, Loading, PageHeader, Panel, StatusBadge, Tabs, Textarea, linkClass } from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { money } from "@/lib/format";
import type { AdminArticleDto, ArticleImageDto, GuideBlock } from "@/lib/types";
import { useApi } from "@/lib/use-api";

export default function GuideEditorPage() {
  return (
    <RequireArea area="moderation">
      <GuideEditor />
    </RequireArea>
  );
}

const HELP = [
  "## Heading, ### Smaller heading",
  "**bold**, _italic_, `code`, [link](https://…) or [link](/rent/lekki-lagos)",
  "- bullet, 1. numbered, > quote",
  "![description](image URL) on its own line, for an image uploaded below",
  "[[listing:{listing id}]] or [[area:{place slug}]] on its own line to embed live listings",
];

function GuideEditor() {
  const { id } = useParams<{ id: string }>();
  const isNew = id === "new";
  const { data, error, reload } = useApi<AdminArticleDto>(isNew ? null : `/api/admin/property/articles/${id}`);
  if (!isNew && error) return <ErrorPanel error={error} onRetry={reload} />;
  if (!isNew && !data) return <Loading />;
  return <Editor key={data?.id ?? "new"} article={data ?? null} />;
}

/** Waits for an uploaded image to be processed. */
async function readyImage(image: ArticleImageDto): Promise<ArticleImageDto> {
  let current = image;
  for (let i = 0; i < 30 && current.status === "Processing"; i++) {
    await new Promise((r) => setTimeout(r, 2000));
    current = await api<ArticleImageDto>(`/api/admin/property/article-images/${image.id}`);
  }
  return current;
}

async function uploadImage(file: File): Promise<ArticleImageDto> {
  const fd = new FormData();
  fd.append("file", file);
  return readyImage(await api<ArticleImageDto>("/api/admin/property/article-images", { method: "POST", body: fd }));
}

function Editor({ article }: { article: AdminArticleDto | null }) {
  const toast = useToast();
  const router = useRouter();
  const [saved, setSaved] = useState(article);
  const [title, setTitle] = useState(article?.title ?? "");
  const [slug, setSlug] = useState(article?.slug ?? "");
  const [summary, setSummary] = useState(article?.summary ?? "");
  const [body, setBody] = useState(article?.body ?? "");
  const [tags, setTags] = useState(article?.tags.join(", ") ?? "");
  const [areas, setAreas] = useState(article?.areaSlugs.join(", ") ?? "");
  const [cover, setCover] = useState<{ id: string; url: string | null } | null>(article?.coverImageId ? { id: article.coverImageId, url: article.coverUrl } : null);
  const [tab, setTab] = useState<"write" | "preview">("write");
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState<ApiError | null>(null);

  const split = (s: string) =>
    s
      .split(",")
      .map((x) => x.trim())
      .filter(Boolean);

  async function save(e?: FormEvent) {
    e?.preventDefault();
    setBusy("save");
    setError(null);
    const payload = { title: title.trim(), slug: slug.trim() || null, summary: summary.trim(), body, coverImageId: cover?.id ?? null, tags: split(tags), areaSlugs: split(areas) };
    try {
      const result = saved
        ? await api<AdminArticleDto>(`/api/admin/property/articles/${saved.id}`, { method: "PUT", body: payload })
        : await api<AdminArticleDto>("/api/admin/property/articles", { method: "POST", body: payload });
      setSaved(result);
      setSlug(result.slug);
      toast("Guide saved");
      if (!saved) router.replace(`/property/guides/${result.id}`);
      return result;
    } catch (err) {
      setError(toApiError(err));
      return null;
    } finally {
      setBusy(null);
    }
  }

  async function publish(on: boolean) {
    const current = await save();
    if (!current) return;
    setBusy(on ? "publish" : "unpublish");
    try {
      setSaved(await api<AdminArticleDto>(`/api/admin/property/articles/${current.id}/${on ? "publish" : "unpublish"}`, { method: "POST" }));
      toast(on ? "Guide published" : "Guide moved back to drafts");
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(null);
    }
  }

  async function remove() {
    if (!saved || !window.confirm(`Delete "${saved.title}"? This can't be undone.`)) return;
    setBusy("delete");
    try {
      await api(`/api/admin/property/articles/${saved.id}`, { method: "DELETE" });
      toast("Guide deleted");
      router.replace("/property/guides");
    } catch (err) {
      setError(toApiError(err));
      setBusy(null);
    }
  }

  async function addImage(file: File | undefined, asCover: boolean) {
    if (!file) return;
    setBusy(asCover ? "cover" : "image");
    setError(null);
    try {
      const image = await uploadImage(file);
      if (image.status !== "Ready") throw new Error(image.error ?? "The image is still processing. Try again in a moment.");
      if (asCover) setCover({ id: image.id, url: image.cardUrl ?? image.url });
      else setBody((b) => `${b.trimEnd()}\n\n![Describe this image](${image.url})\n`);
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(null);
    }
  }

  return (
    <>
      <PageHeader
        title={saved ? saved.title : "New guide"}
        subtitle={
          <>
            <Link href="/property/guides" className={linkClass}>
              All guides
            </Link>
            {saved && (
              <>
                {" · "}
                {saved.status === "Published" ? (
                  <a href={saved.publicUrl} target="_blank" rel="noopener noreferrer" className={linkClass}>
                    View on PropertyLink
                  </a>
                ) : (
                  "Draft (not public)"
                )}
              </>
            )}
          </>
        }
        action={saved && (saved.status === "Published" ? <StatusBadge tone="ok">Published</StatusBadge> : <StatusBadge tone="neutral">Draft</StatusBadge>)}
      />
      <form onSubmit={save} className="grid gap-4 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)]" noValidate>
        <Panel>
          <div className="space-y-4">
            <Input label="Title" value={title} onChange={(e) => setTitle(e.target.value)} error={error?.field("title")} maxLength={150} required />
            <Textarea label="Summary" rows={2} value={summary} onChange={(e) => setSummary(e.target.value)} error={error?.field("summary")} counter={{ max: 300 }} hint="Shown in the guides list and search results." />
            <Tabs
              label="Body"
              value={tab}
              onChange={setTab}
              items={[
                { value: "write", label: "Write" },
                { value: "preview", label: "Preview" },
              ]}
            />
            {tab === "write" ? (
              <>
                <Textarea label="Body (markdown)" rows={22} value={body} onChange={(e) => setBody(e.target.value)} error={error?.field("body")} className="font-mono text-sm" />
                <ul className="list-disc space-y-0.5 pl-5 text-xs text-muted">
                  {HELP.map((h) => (
                    <li key={h}>{h}</li>
                  ))}
                  <li>Raw HTML isn&apos;t allowed: it shows as text.</li>
                </ul>
                <label className="block text-sm">
                  <span className="font-medium">Add an image to the body</span>
                  <input type="file" accept="image/jpeg,image/png,image/webp" className="mt-1 block text-sm" disabled={busy !== null} onChange={(e) => void addImage(e.target.files?.[0], false)} />
                  {busy === "image" && <span className="text-xs text-muted">Uploading and preparing…</span>}
                </label>
              </>
            ) : (
              <Preview body={body} />
            )}
          </div>
        </Panel>
        <div className="space-y-4">
          <Panel title="Details">
            <div className="space-y-4">
              <Input label="Address" value={slug} onChange={(e) => setSlug(e.target.value)} error={error?.field("slug")} className="font-mono" hint="/guides/… Leave empty to make it from the title." />
              <Input label="Tags" value={tags} onChange={(e) => setTags(e.target.value)} error={error?.field("tags")} hint="Comma separated, e.g. renting tips, lekki" />
              <Input label="Places" value={areas} onChange={(e) => setAreas(e.target.value)} error={error?.field("areaSlugs")} hint="Place slugs, comma separated, e.g. lekki-lagos, lagos. The guide is listed on their area pages." />
              <div>
                <span className="block text-sm font-medium">Cover image</span>
                {cover?.url && <img src={cover.url} alt="" className="mt-1 aspect-[16/9] w-full rounded-control bg-concrete object-cover" />}
                <input type="file" accept="image/jpeg,image/png,image/webp" className="mt-1 block text-sm" disabled={busy !== null} onChange={(e) => void addImage(e.target.files?.[0], true)} />
                {busy === "cover" && <span className="text-xs text-muted">Uploading and preparing…</span>}
                {cover && (
                  <button type="button" className="mt-1 text-xs underline" onClick={() => setCover(null)}>
                    Remove cover
                  </button>
                )}
                {error?.field("coverImageId") && <p className="text-xs text-stop">{error.field("coverImageId")}</p>}
              </div>
            </div>
          </Panel>
          <FormErrors error={error} fields={["title", "slug", "summary", "body", "tags", "areaSlugs", "coverImageId"]} />
          <div className="flex flex-wrap gap-2">
            <Button type="submit" loading={busy === "save"} disabled={busy !== null && busy !== "save"}>
              Save
            </Button>
            {saved?.status === "Published" ? (
              <Button type="button" variant="secondary" loading={busy === "unpublish"} onClick={() => void publish(false)}>
                Unpublish
              </Button>
            ) : (
              <Button type="button" variant="secondary" loading={busy === "publish"} onClick={() => void publish(true)}>
                Save and publish
              </Button>
            )}
            {saved && (
              <Button type="button" variant="danger" loading={busy === "delete"} onClick={() => void remove()}>
                Delete
              </Button>
            )}
          </div>
        </div>
      </form>
    </>
  );
}

/** The body as the public page will show it: the API renders the markdown (the same safe renderer) and fills the embeds. */
function Preview({ body }: { body: string }) {
  const [blocks, setBlocks] = useState<GuideBlock[] | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  useEffect(() => {
    const ctrl = new AbortController();
    api<GuideBlock[]>("/api/admin/property/articles/preview", { method: "POST", body: { body }, signal: ctrl.signal }).then(
      (b) => {
        setBlocks(b);
        setError(null);
      },
      (e) => !ctrl.signal.aborted && setError(toApiError(e)),
    );
    return () => ctrl.abort();
  }, [body]);
  if (error) return <ErrorPanel error={error} />;
  if (!blocks) return <Loading />;
  if (blocks.length === 0) return <p className="text-sm text-muted">Nothing to preview yet.</p>;
  return (
    <div className="space-y-4 rounded-control border border-line p-4">
      {blocks.map((b, i) =>
        b.type === "html" ? (
          <div
            key={i}
            className="text-sm leading-relaxed [&_a]:underline [&_blockquote]:border-l-4 [&_blockquote]:pl-3 [&_code]:bg-concrete [&_h2]:mt-4 [&_h2]:text-lg [&_h2]:font-semibold [&_h3]:mt-3 [&_h3]:font-semibold [&_img]:rounded-control [&_ol]:list-decimal [&_ol]:pl-5 [&_p]:mt-2 [&_ul]:list-disc [&_ul]:pl-5"
            dangerouslySetInnerHTML={{ __html: b.html }}
          />
        ) : b.type === "listing" ? (
          <div key={i} className="flex gap-3 rounded-control border border-line p-2 text-sm">
            {b.listing.coverUrl && <img src={b.listing.coverUrl} alt="" className="h-16 w-24 rounded-control object-cover" />}
            <span>
              <span className="block font-medium">{b.listing.title}</span>
              <span className="block text-muted">
                {money(b.listing.priceMinor, b.listing.currency)} · {b.listing.areaName} · {b.listing.agencyName}
              </span>
            </span>
          </div>
        ) : (
          <div key={i} className="rounded-control border border-line p-2 text-sm">
            <span className="font-medium">Homes in {b.area.name}</span>
            <span className="block text-muted">{b.listings.length ? b.listings.map((l) => l.title).join(" · ") : "No live homes there right now."}</span>
          </div>
        ),
      )}
      <p className="text-xs text-muted">Listings that aren&apos;t live are left out, on the public page too.</p>
    </div>
  );
}
