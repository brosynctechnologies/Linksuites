"use client";

import { ApiErrorView, Card, EmptyState, PageHeader, PageLoader } from "@/components/ui";
import { useApi } from "@/lib/use-api";
import type { ChildTransportDto } from "@/lib/types/operations";
import { ChildGate, money, useChild, useChildPath } from "../_shared";

export default function ParentTransportPage() {
  return (
    <ChildGate>
      <Transport />
    </ChildGate>
  );
}

function Transport() {
  const { child } = useChild();
  const path = useChildPath("/transport");
  const { data, error, loading, reload } = useApi<ChildTransportDto | null>(path);
  return (
    <div className="space-y-5">
      <PageHeader title="Transport" subtitle={child ? `${child.name}'s school bus this term` : undefined} />
      {error && <ApiErrorView error={error} onRetry={reload} />}
      {loading && !data && <PageLoader />}
      {!loading && !error && !data && <EmptyState title="No school bus this term" text="Your child isn't on a school bus route this term. Ask the school office if they should be." />}
      {data && (
        <Card>
          <dl className="grid gap-x-6 gap-y-3 text-sm sm:grid-cols-2">
            <Item label="Route" value={data.route} />
            <Item label="Stop" value={data.stop} />
            <Item label="Pick-up" value={data.pickupTime ?? "Ask the school"} />
            <Item label="Drop-off" value={data.dropOffTime ?? "Ask the school"} />
            {data.bus && <Item label="Bus" value={`${data.bus}${data.plateNo ? ` (${data.plateNo})` : ""}`} />}
            {(data.driverName || data.driverPhone) && <Item label="Driver" value={[data.driverName, data.driverPhone].filter(Boolean).join(", ")} />}
            <Item label="Fee" value={data.feeMinor > 0 ? `${money(data.feeMinor)} for ${data.termName}, on the fee invoice` : "No transport fee"} />
          </dl>
        </Card>
      )}
    </div>
  );
}

function Item({ label, value }: { label: string; value: string }) {
  return (
    <div>
      <dt className="text-xs font-bold text-muted">{label}</dt>
      <dd className="font-bold break-words text-ink">{value}</dd>
    </div>
  );
}
