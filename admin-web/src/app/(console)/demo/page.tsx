"use client";

import { useState } from "react";
import { ConfirmDialog } from "@/components/confirm";
import { RequireArea } from "@/components/console";
import { RefreshIcon } from "@/components/icons";
import { useToast } from "@/components/toast";
import { Button, EmptyState, ErrorPanel, Input, Loading, Mono, PageHeader, Panel, StatusBadge, TableScroll } from "@/components/ui";
import { api } from "@/lib/api";
import { num, stamp } from "@/lib/format";
import { useApi } from "@/lib/use-api";

/** GET /api/platform/demo (docs/PLATFORM_API.md, Demo data). */
interface DemoBusiness {
  id: string;
  name: string;
  slug: string;
  product: string;
  demoKey: string | null;
  createdAt: string;
  seededAt: string | null;
  members: number;
}
interface DemoRun {
  at: string;
  by: string | null;
  summary: string;
}
interface DemoStatus {
  businesses: DemoBusiness[];
  demoAccounts: number;
  products: string[];
  lastSeed: DemoRun | null;
  lastRemoval: DemoRun | null;
}
interface DemoRemoveOutcome {
  businesses: number;
  rows: number;
  accounts: number;
  accountsKept: number;
}

const PRODUCT_NAMES: Record<string, string> = { school: "SchoolLink", care: "CareLink" };
const CONFIRM_WORD = "REMOVE";

export default function DemoPage() {
  return (
    <RequireArea area="admins">
      <Demo />
    </RequireArea>
  );
}

function Demo() {
  const toast = useToast();
  const { data, error, loading, reload } = useApi<DemoStatus>("/api/platform/demo");
  const [confirming, setConfirming] = useState(false);
  const [typed, setTyped] = useState("");
  const list = data?.businesses ?? [];

  async function remove() {
    const r = await api<DemoRemoveOutcome>("/api/platform/demo/remove", { method: "POST", body: { confirm: typed.trim() } });
    setConfirming(false);
    setTyped("");
    toast(
      `Removed ${num(r.businesses)} demo businesses and ${num(r.accounts)} demo accounts.` +
        (r.accountsKept > 0 ? ` Kept ${num(r.accountsKept)} accounts that also belong to real businesses.` : ""),
    );
    reload();
  }

  return (
    <>
      <PageHeader
        title="Demo data"
        subtitle="Demo businesses made on the server with the demo seed command. They are left out of revenue, payments, reports, campaigns, SMS and plan billing, and send no email except sign-in codes."
        action={
          <div className="flex gap-2">
            <Button variant="secondary" onClick={reload} loading={loading && !!data}>
              <RefreshIcon className="h-4 w-4" /> Refresh
            </Button>
            <Button variant="danger" onClick={() => setConfirming(true)} disabled={!data || (list.length === 0 && data.demoAccounts === 0)}>
              Remove all demo data
            </Button>
          </div>
        }
      />
      {error && <ErrorPanel error={error} onRetry={reload} />}
      {!data && !error && <Loading />}
      {data && (
        <>
          <Panel title="Seeding">
            <dl className="grid gap-3 text-sm sm:grid-cols-3">
              <div>
                <dt className="text-muted">Last seed</dt>
                <dd>{data.lastSeed ? `${stamp(data.lastSeed.at)} by ${data.lastSeed.by ?? "an admin"}` : "Never"}</dd>
                {data.lastSeed?.summary && <dd className="text-xs text-muted">{data.lastSeed.summary}</dd>}
              </div>
              <div>
                <dt className="text-muted">Last removal</dt>
                <dd>{data.lastRemoval ? `${stamp(data.lastRemoval.at)} by ${data.lastRemoval.by ?? "an admin"}` : "Never"}</dd>
                {data.lastRemoval?.summary && <dd className="text-xs text-muted">{data.lastRemoval.summary}</dd>}
              </div>
              <div>
                <dt className="text-muted">Demo accounts</dt>
                <dd className="tnum">{num(data.demoAccounts)}</dd>
              </div>
            </dl>
            <p className="mt-4 text-sm text-muted">
              Seed or reseed on the server:{" "}
              <Mono>dotnet Saas.Api.dll demo seed --owner &lt;email&gt; --product {[...data.products, "all"].join("|")} [--reseed]</Mono>
            </p>
          </Panel>
          <Panel flush title="Demo businesses" className="mt-4">
            {list.length === 0 ? (
              <EmptyState title="No demo businesses" text="Run the demo seed command on the server to make them." />
            ) : (
              <TableScroll label="Demo businesses">
                <table className="data-table min-w-[760px]">
                  <thead>
                    <tr>
                      <th>Business</th>
                      <th>Product</th>
                      <th>Demo key</th>
                      <th className="num">Team</th>
                      <th>Seeded</th>
                    </tr>
                  </thead>
                  <tbody>
                    {list.map((b) => (
                      <tr key={b.id}>
                        <td>
                          <span className="block font-medium">{b.name}</span>
                          <Mono className="text-xs text-muted">/{b.slug}</Mono>
                        </td>
                        <td>{PRODUCT_NAMES[b.product] ?? b.product}</td>
                        <td>
                          <Mono>{b.demoKey ?? "-"}</Mono>
                        </td>
                        <td className="num tnum">{num(b.members)}</td>
                        <td>
                          {b.seededAt ? stamp(b.seededAt) : <StatusBadge tone="wait">Incomplete: reseed or remove</StatusBadge>}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </TableScroll>
            )}
          </Panel>
        </>
      )}
      <ConfirmDialog
        open={confirming}
        onClose={() => {
          setConfirming(false);
          setTyped("");
        }}
        title="Remove all demo data"
        effect={`This permanently deletes ${num(list.length)} demo businesses with all their data, and the ${num(data?.demoAccounts ?? 0)} accounts made only for them. Real businesses and accounts are not touched. It is recorded in the audit log.`}
        confirmLabel="Remove all demo data"
        danger
        customer={false}
        fields={["confirm"]}
        canConfirm={typed.trim() === CONFIRM_WORD}
        onConfirm={remove}
      >
        {(err) => (
          <Input
            label={`Type ${CONFIRM_WORD} to confirm`}
            value={typed}
            onChange={(e) => setTyped(e.target.value)}
            autoComplete="off"
            error={err?.field("confirm") ?? undefined}
          />
        )}
      </ConfirmDialog>
    </>
  );
}
