import type { Metadata } from "next";
import Link from "next/link";
import { notFound } from "next/navigation";
import { Suspense, type CSSProperties } from "react";
import { APP_NAME } from "@/lib/config";
import { formatMoney } from "@/lib/money";
import { accentOf, getPublicOrder, getStore, readableOn } from "@/lib/storefront";
import { PayOnline } from "@/components/store/pay-online";
import type { OrderStatus, PublicOrderDto } from "@/lib/types";
import { StoreSkeleton } from "@/components/store/store-shell";
import { PaymentBadge, StatusBadge } from "@/components/badges";
import { WhatsAppIcon } from "@/components/icons";
import { OrderTicket, type TicketRow } from "@/components/order-ticket";

type Props = PageProps<"/o/[code]">;

export async function generateMetadata(): Promise<Metadata> {
  return { title: "Your order", robots: { index: false }, alternates: {} };
}

export default function OrderPage(props: Props) {
  return (
    <Suspense fallback={<StoreSkeleton />}>
      <Order {...props} />
    </Suspense>
  );
}

const STEPS: { status: OrderStatus; label: string; text: string }[] = [
  { status: "New", label: "Order placed", text: "The seller has received your order." },
  { status: "Confirmed", label: "Confirmed", text: "The seller confirmed your order." },
  { status: "Paid", label: "Paid", text: "Payment received." },
  { status: "Delivered", label: "Delivered", text: "Your order is complete." },
];

function stepDone(order: PublicOrderDto, step: OrderStatus) {
  // Paid reflects the payment itself: an order can be delivered before it is paid (pay on delivery).
  if (step === "Paid") return order.paymentStatus === "Paid";
  // The "Paid" stage ranks like Confirmed, so it never ticks Delivered.
  const rank: Record<OrderStatus, number> = { New: 0, Confirmed: 1, Paid: 1, Delivered: 2, Cancelled: -1 };
  return rank[order.status] >= rank[step];
}

async function Order({ params }: Props) {
  const { code: token } = await params; // the folder keeps its name; the segment is the order's link token
  // Links sent before the security update used the short order code; those no longer open the order.
  if (token.length < 32) return <OldOrderLink />;
  const order = await getPublicOrder(token);
  if (!order) notFound();
  // The pay button wears the store's own colour (green stays for WhatsApp).
  const store = order.canPayOnline ? await getStore(order.storeSlug).catch(() => null) : null;
  // A store without its own colour gets indigo ink here, not the storefront's default green.
  const accent = store?.themeColor && accentOf(store.themeColor) !== accentOf(null) ? accentOf(store.themeColor) : "#1b1f3b";
  const c = order.currency;
  const cancelled = order.status === "Cancelled";
  const placed = new Date(order.createdAt);

  const rows: TicketRow[] = [{ label: "Subtotal", value: formatMoney(order.subtotalMinor, c) }];
  if (order.fulfilment === "Delivery") {
    rows.push({ label: "Delivery", value: order.deliveryToBeAgreed ? "To be agreed" : order.deliveryFeeMinor === 0 ? "Free" : formatMoney(order.deliveryFeeMinor, c) });
  } else {
    rows.push({ label: "Fulfilment", value: "Pickup" });
  }
  if (order.discountMinor > 0) {
    rows.push({ label: "Discount", value: `−${formatMoney(order.discountMinor, c)}`, tone: "discount" });
  }

  return (
    <div className="min-h-screen bg-paper" style={{ "--accent": accent, "--accent-ink": readableOn(accent) } as CSSProperties}>
      <main id="main" tabIndex={-1} className="mx-auto max-w-[560px] space-y-6 px-4 pt-4 pb-10 outline-none">
        <Link
          href={`/${order.storeSlug}`}
          className="-ml-2 inline-flex min-h-11 items-center gap-1 rounded-control pr-2 text-sm font-semibold text-ink-2 hover:text-ink"
        >
          <svg viewBox="0 0 24 24" width={20} height={20} fill="none" stroke="currentColor" strokeWidth={2} aria-hidden="true">
            <path d="m15 18-6-6 6-6" strokeLinecap="round" strokeLinejoin="round" />
          </svg>
          {order.storeName}
        </Link>

        <h1 className="sr-only">Order #{order.number}</h1>

        <OrderTicket
          number={order.number}
          kicker={order.storeName}
          status={
            <>
              <StatusBadge status={order.status} />
              <PaymentBadge status={order.paymentStatus} />
            </>
          }
          meta={
            <span className="flex flex-wrap gap-x-4 gap-y-0.5">
              <span>
                Code <span className="font-semibold text-ink-2">{order.code}</span>
              </span>
              {!Number.isNaN(placed.getTime()) && (
                <span>{placed.toLocaleString("en-GB", { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" })}</span>
              )}
            </span>
          }
          lines={order.items.map((it, i) => ({
            key: String(i),
            quantity: it.quantity,
            name: it.name,
            variant: it.variant,
            amount: formatMoney(it.lineTotalMinor, c),
          }))}
          rows={rows}
          total={formatMoney(order.totalMinor, c)}
          footer={
            <p className="flex justify-between text-xs text-subtle">
              <span>Payment</span>
              <span>{order.paymentStatus}</span>
            </p>
          }
        />

        <PayOnline order={order} />

        <div>
          <a
            href={order.whatsappUrl}
            className="flex min-h-13 w-full items-center justify-center gap-2.5 rounded-control bg-leaf px-5 font-semibold text-white transition-colors hover:bg-leaf-hover"
          >
            <WhatsAppIcon />
            Open WhatsApp again
          </a>
          <p className="mt-2 text-sm text-muted">Didn&apos;t send the message? Tap the button to send your order to the seller.</p>
        </div>

        <section className="rounded-panel border border-line bg-surface p-4 sm:p-5" aria-labelledby="status-heading">
          <h2 id="status-heading" className="mb-4 font-display text-lg font-bold text-ink">
            Status
          </h2>
          {cancelled ? (
            <p className="rounded-control bg-hibiscus-soft p-3.5 text-sm text-hibiscus-deep">
              This order was cancelled. Contact the seller on WhatsApp if this is unexpected.
            </p>
          ) : (
            <ol className="space-y-5">
              {STEPS.map((s, i) => {
                const done = stepDone(order, s.status);
                return (
                  <li key={s.status} className="relative flex gap-3">
                    {i < STEPS.length - 1 && (
                      <span
                        className={`absolute top-7 left-[13px] h-[calc(100%-0.75rem)] w-0.5 ${done ? "bg-ink" : "bg-line"}`}
                        aria-hidden="true"
                      />
                    )}
                    <span
                      className={`relative z-10 flex h-7 w-7 shrink-0 items-center justify-center rounded-full text-xs font-bold ${
                        done ? "bg-ink text-white" : "border-2 border-line-strong bg-surface text-subtle"
                      }`}
                      aria-hidden="true"
                    >
                      {done ? (
                        <svg viewBox="0 0 24 24" width={14} height={14} fill="none" stroke="currentColor" strokeWidth={3}>
                          <path d="M20 6 9 17l-5-5" strokeLinecap="round" strokeLinejoin="round" />
                        </svg>
                      ) : (
                        i + 1
                      )}
                    </span>
                    <div className="pt-0.5">
                      <p className={`text-sm font-semibold ${done ? "text-ink" : "text-subtle"}`}>
                        {s.label}
                        <span className="sr-only">{done ? " (done)" : " (pending)"}</span>
                      </p>
                      {done && <p className="text-xs text-muted">{s.text}</p>}
                    </div>
                  </li>
                );
              })}
            </ol>
          )}
        </section>

        {order.showBranding && (
          <p className="pt-2 text-center text-xs text-subtle">
            Powered by{" "}
            <Link href="/" className="font-semibold text-ink-2 underline-offset-2 hover:underline">
              {APP_NAME}
            </Link>
          </p>
        )}
      </main>
    </div>
  );
}

function OldOrderLink() {
  return (
    <div className="min-h-screen bg-paper">
      <main id="main" tabIndex={-1} className="mx-auto max-w-[560px] space-y-4 px-4 pt-16 pb-10 outline-none">
        <h1 className="text-2xl font-semibold text-ink">This order link has changed</h1>
        <p className="text-ink-2">
          To keep orders private, order links now use a longer secure address, so this older link no longer opens the order.
          Your order is safe and the seller can still see it. Message the seller with your order number for an update.
        </p>
        <p className="text-sm text-subtle">
          <Link href="/" className="font-semibold text-ink-2 underline-offset-2 hover:underline">
            {APP_NAME}
          </Link>
        </p>
      </main>
    </div>
  );
}
