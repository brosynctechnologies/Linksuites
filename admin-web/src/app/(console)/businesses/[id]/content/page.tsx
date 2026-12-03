"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useState } from "react";
import { ConfirmDialog } from "@/components/confirm";
import { RequireArea } from "@/components/console";
import { ArrowUpIcon, ChevronLeftIcon } from "@/components/icons";
import { useToast } from "@/components/toast";
import { Button, Checkbox, EmptyState, ErrorPanel, Input, Loading, PageHeader, Panel, ProductChip, StatusBadge, Textarea, cx } from "@/components/ui";
import { api } from "@/lib/api";
import { productName } from "@/lib/products";
import type { BusinessDetailDto } from "@/lib/types";
import { useApi } from "@/lib/use-api";

// docs/PLATFORM_API.md, "Customer content". Support and super admins fix a business's public content when the business asks; every save
// asks for a reason, is audited with before and after, and emails the owner. Prices, stock and payments are not editable here.

interface ListingSummary {
  id: string;
  title: string;
  status: string;
  photos: number;
}
interface Photo {
  id: string;
  thumbUrl: string | null;
  position: number;
  hidden: boolean;
  status: string;
}
interface ListingContent {
  id: string;
  title: string;
  description: string;
  status: string;
  photos: Photo[];
}
interface ProductImage {
  id: string;
  url: string;
  position: number;
}
interface ProductContent {
  id: string;
  name: string;
  description: string | null;
  images: ProductImage[];
}
interface StoreContent {
  name: string;
  description: string | null;
  logoUrl: string | null;
  coverUrl: string | null;
  products: ProductContent[];
}

export default function ContentPage() {
  return (
    <RequireArea area="business.support">
      <Content />
    </RequireArea>
  );
}

function Content() {
  const { id } = useParams<{ id: string }>();
  const { data: b, error, reload } = useApi<BusinessDetailDto>(`/api/platform/businesses/${id}`);
  const back = (
    <Link href={`/businesses/${id}`} className="mb-2 inline-flex min-h-10 items-center gap-1 text-sm text-muted hover:text-graphite">
      <ChevronLeftIcon className="h-4 w-4" /> Business
    </Link>
  );
  if (!b) return <>{back}{error ? <ErrorPanel error={error} onRetry={reload} /> : <Loading />}</>;
  return (
    <>
      {back}
      <PageHeader title={`Edit content: ${b.name}`} subtitle="Only when the business asks. The owner is emailed what you changed, your name and the reason.">
        <div className="mt-2">
          <ProductChip product={b.product} />
        </div>
      </PageHeader>
      {b.product === "property" ? (
        <Listings businessId={id} />
      ) : b.product === "whatsapp-orders" ? (
        <Store businessId={id} />
      ) : (
        <EmptyState title="Nothing to edit here" text={`Content editing covers PropertyLink listings and OrderLink stores, not ${productName(b.product)}.`} />
      )}
    </>
  );
}

/** Moves item i one place up (-1) or down (+1). */
function move<T>(list: T[], i: number, by: -1 | 1): T[] {
  const j = i + by;
  if (j < 0 || j >= list.length) return list;
  const next = [...list];
  [next[i], next[j]] = [next[j], next[i]];
  return next;
}

function MoveButtons({ index, count, onMove, label }: { index: number; count: number; onMove: (by: -1 | 1) => void; label: string }) {
  return (
    <div className="flex gap-1">
      <Button variant="ghost" onClick={() => onMove(-1)} disabled={index === 0} aria-label={`Move ${label} earlier`}>
        <ArrowUpIcon className="h-4 w-4" />
      </Button>
      <Button variant="ghost" onClick={() => onMove(1)} disabled={index === count - 1} aria-label={`Move ${label} later`}>
        <ArrowUpIcon className="h-4 w-4 rotate-180" />
      </Button>
    </div>
  );
}

// ---------- PropertyLink ----------

function Listings({ businessId }: { businessId: string }) {
  const { data, error, reload } = useApi<ListingSummary[]>(`/api/platform/content/businesses/${businessId}/listings`);
  const [open, setOpen] = useState<string | null>(null);
  if (!data) return error ? <ErrorPanel error={error} onRetry={reload} /> : <Loading />;
  if (data.length === 0) return <EmptyState title="No listings yet" />;
  return (
    <div className="space-y-4">
      <Panel title="Listings" flush>
        <ul className="divide-y divide-line">
          {data.map((l) => (
            <li key={l.id} className="flex flex-wrap items-center gap-3 px-4 py-3">
              <span className="min-w-0 flex-1 font-medium">{l.title}</span>
              <StatusBadge status={l.status} />
              <span className="text-sm text-muted">{l.photos} photos</span>
              <Button variant={open === l.id ? "primary" : "secondary"} onClick={() => setOpen(open === l.id ? null : l.id)}>
                {open === l.id ? "Close" : "Edit"}
              </Button>
            </li>
          ))}
        </ul>
      </Panel>
      {open && <ListingEditor key={open} listingId={open} onSaved={reload} />}
    </div>
  );
}

function ListingEditor({ listingId, onSaved }: { listingId: string; onSaved: () => void }) {
  const toast = useToast();
  const { data, error, reload, setData } = useApi<ListingContent>(`/api/platform/content/listings/${listingId}`);
  const [draft, setDraft] = useState<ListingContent | null>(null);
  const [confirming, setConfirming] = useState(false);
  if (!data) return error ? <ErrorPanel error={error} onRetry={reload} /> : <Loading />;
  const v = draft ?? data;
  const set = (patch: Partial<ListingContent>) => setDraft({ ...v, ...patch });
  return (
    <Panel title={`Edit "${data.title}"`}>
      <div className="space-y-4">
        <Input label="Title" value={v.title} maxLength={120} onChange={(e) => set({ title: e.target.value })} />
        <Textarea label="Description" rows={8} value={v.description} counter={{ max: 5000 }} onChange={(e) => set({ description: e.target.value })} />
        <fieldset>
          <legend className="text-sm font-medium text-graphite">Photos: order and which show on the public listing</legend>
          {v.photos.length === 0 ? (
            <p className="mt-2 text-sm text-muted">No photos.</p>
          ) : (
            <ol className="mt-2 space-y-2">
              {v.photos.map((p, i) => (
                <li key={p.id} className={cx("flex items-center gap-3 rounded-md border border-line p-2", p.hidden && "opacity-60")}>
                  {p.thumbUrl ? <img src={p.thumbUrl} alt="" className="h-12 w-16 rounded object-cover" /> : <span className="h-12 w-16 rounded bg-line" />}
                  <span className="tnum text-sm text-muted">{i + 1}</span>
                  <div className="flex-1">
                    <Checkbox
                      label="Shown on the listing"
                      checked={!p.hidden}
                      onChange={(shown) => set({ photos: v.photos.map((x) => (x.id === p.id ? { ...x, hidden: !shown } : x)) })}
                    />
                  </div>
                  <MoveButtons index={i} count={v.photos.length} label={`photo ${i + 1}`} onMove={(by) => set({ photos: move(v.photos, i, by) })} />
                </li>
              ))}
            </ol>
          )}
        </fieldset>
        <div className="flex flex-wrap gap-2">
          <Button onClick={() => setConfirming(true)} disabled={!draft}>
            Save changes
          </Button>
          {draft && (
            <Button variant="ghost" onClick={() => setDraft(null)}>
              Undo changes
            </Button>
          )}
        </div>
      </div>
      <ConfirmDialog
        open={confirming}
        onClose={() => setConfirming(false)}
        title="Save listing changes"
        effect="Changes the agency's public listing now. The price and payments are not touched. The owner is emailed what changed, your name and this reason."
        confirmLabel="Save changes"
        reason
        reasonHint="The owner sees this reason. It is also saved in the audit log with the before and after."
        onConfirm={async (reason) => {
          const saved = await api<ListingContent>(`/api/platform/content/listings/${listingId}`, {
            method: "PUT",
            body: {
              title: v.title,
              description: v.description,
              photoOrder: v.photos.map((p) => p.id),
              hiddenPhotoIds: v.photos.filter((p) => p.hidden).map((p) => p.id),
              reason,
            },
          });
          setData(saved);
          setDraft(null);
          setConfirming(false);
          toast("Listing saved");
          onSaved();
        }}
      />
    </Panel>
  );
}

// ---------- OrderLink ----------

function Store({ businessId }: { businessId: string }) {
  const toast = useToast();
  const { data, error, reload } = useApi<StoreContent>(`/api/platform/content/stores/${businessId}`);
  const [draft, setDraft] = useState<{ name: string; description: string; removeLogo: boolean; removeCover: boolean } | null>(null);
  const [confirming, setConfirming] = useState(false);
  if (!data) return error ? <ErrorPanel error={error} onRetry={reload} /> : <Loading />;
  const v = draft ?? { name: data.name, description: data.description ?? "", removeLogo: false, removeCover: false };
  const set = (patch: Partial<typeof v>) => setDraft({ ...v, ...patch });
  return (
    <div className="space-y-4">
      <Panel title="Store">
        <div className="space-y-4">
          <Input label="Store name" value={v.name} maxLength={80} onChange={(e) => set({ name: e.target.value })} />
          <Textarea label="Description" value={v.description} counter={{ max: 500 }} onChange={(e) => set({ description: e.target.value })} />
          {data.logoUrl && <Checkbox label="Remove the logo" checked={v.removeLogo} onChange={(removeLogo) => set({ removeLogo })} />}
          {data.coverUrl && <Checkbox label="Remove the cover image" checked={v.removeCover} onChange={(removeCover) => set({ removeCover })} />}
          <Button onClick={() => setConfirming(true)} disabled={!draft}>
            Save store
          </Button>
        </div>
      </Panel>
      <ConfirmDialog
        open={confirming}
        onClose={() => setConfirming(false)}
        title="Save store changes"
        effect="Changes the public store now. Prices and payments are not touched. The owner is emailed what changed, your name and this reason."
        confirmLabel="Save store"
        reason
        reasonHint="The owner sees this reason. It is also saved in the audit log with the before and after."
        onConfirm={async (reason) => {
          await api(`/api/platform/content/stores/${businessId}`, {
            method: "PUT",
            body: { name: v.name, description: v.description, removeLogo: v.removeLogo, removeCover: v.removeCover, reason },
          });
          setDraft(null);
          setConfirming(false);
          toast("Store saved");
          reload();
        }}
      />
      <Panel title="Products" flush>
        {data.products.length === 0 ? (
          <div className="p-4">
            <EmptyState title="No products yet" />
          </div>
        ) : (
          <ul className="divide-y divide-line">
            {data.products.map((p) => (
              <ProductRow key={p.id} product={p} onSaved={reload} />
            ))}
          </ul>
        )}
      </Panel>
    </div>
  );
}

function ProductRow({ product, onSaved }: { product: ProductContent; onSaved: () => void }) {
  const toast = useToast();
  const [draft, setDraft] = useState<ProductContent | null>(null);
  const [confirming, setConfirming] = useState(false);
  const v = draft ?? product;
  const set = (patch: Partial<ProductContent>) => setDraft({ ...v, ...patch });
  return (
    <li className="space-y-3 px-4 py-4">
      {draft === null ? (
        <div className="flex items-center gap-3">
          <span className="flex-1 font-medium">{product.name}</span>
          <span className="text-sm text-muted">{product.images.length} images</span>
          <Button variant="secondary" onClick={() => setDraft(product)}>
            Edit
          </Button>
        </div>
      ) : (
        <>
          <Input label="Name" value={v.name} maxLength={120} onChange={(e) => set({ name: e.target.value })} />
          <Textarea label="Description" value={v.description ?? ""} counter={{ max: 2000 }} onChange={(e) => set({ description: e.target.value })} />
          <fieldset>
            <legend className="text-sm font-medium text-graphite">Images (the first is the main one)</legend>
            {v.images.length === 0 ? (
              <p className="mt-2 text-sm text-muted">No images.</p>
            ) : (
              <ol className="mt-2 space-y-2">
                {v.images.map((img, i) => (
                  <li key={img.id} className="flex items-center gap-3 rounded-md border border-line p-2">
                    <img src={img.url} alt="" className="h-12 w-12 rounded object-cover" />
                    <span className="tnum flex-1 text-sm text-muted">{i + 1}</span>
                    <MoveButtons index={i} count={v.images.length} label={`image ${i + 1}`} onMove={(by) => set({ images: move(v.images, i, by) })} />
                    <Button variant="ghost" onClick={() => set({ images: v.images.filter((x) => x.id !== img.id) })}>
                      Remove
                    </Button>
                  </li>
                ))}
              </ol>
            )}
          </fieldset>
          <div className="flex flex-wrap gap-2">
            <Button onClick={() => setConfirming(true)}>Save product</Button>
            <Button variant="ghost" onClick={() => setDraft(null)}>
              Cancel
            </Button>
          </div>
        </>
      )}
      <ConfirmDialog
        open={confirming}
        onClose={() => setConfirming(false)}
        title={`Save "${product.name}"`}
        effect="Changes the product's public page now; removed images are gone from it. The price, stock and options are not touched. The owner is emailed what changed, your name and this reason."
        confirmLabel="Save product"
        reason
        reasonHint="The owner sees this reason. It is also saved in the audit log with the before and after."
        onConfirm={async (reason) => {
          await api(`/api/platform/content/products/${product.id}`, {
            method: "PUT",
            body: { name: v.name, description: v.description ?? "", imageOrder: v.images.map((i) => i.id), reason },
          });
          setDraft(null);
          setConfirming(false);
          toast("Product saved");
          onSaved();
        }}
      />
    </li>
  );
}
