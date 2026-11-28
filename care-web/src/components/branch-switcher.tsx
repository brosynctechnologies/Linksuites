"use client";

import { useId, useState } from "react";
import { api, toApiError, type ApiError } from "@/lib/api";
import { setAuth, useAuth } from "@/lib/auth";
import { useApi } from "@/lib/use-api";
import type { AuthResponse } from "@/lib/types";
import type { MyBusinessDto } from "@/lib/types/branches";
import { cx, inputClass } from "./styles";

const ROLE_LABELS: Record<string, string> = { Owner: "director", Admin: "admin", Accountant: "cashier", Staff: "staff" };

/**
 * Wave 4 multi-branch: moves a member of several clinics (branches) between them. Renders nothing unless GET /api/me/businesses returns
 * more than one. `dark` styles it for the theatre rail. Hidden in a support view. Each branch is its own clinic: switching signs in to it.
 */
export function BranchSwitcher({ className, dark }: { className?: string; dark?: boolean }) {
  const id = useId();
  const auth = useAuth();
  const support = !!auth?.support;
  const { data } = useApi<MyBusinessDto[]>(support || !auth?.tenant ? null : "/api/me/businesses", { nonce: auth?.tenant?.id });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const list = Array.isArray(data) ? data : [];
  if (support || list.length <= 1) return null;
  const current = list.find((b) => b.current)?.tenantId ?? "";

  async function switchTo(tenantId: string) {
    if (!tenantId || tenantId === current) return;
    setBusy(true);
    setError(null);
    try {
      const res = await api<AuthResponse>("/api/auth/switch", { method: "POST", body: { tenantId } });
      setAuth(res);
      // A hard navigation on purpose: every page and in-memory request (the staff profile above all) starts fresh for the other branch.
      // eslint-disable-next-line @next/next/no-location-assign-relative-destination
      window.location.assign("/app");
    } catch (e) {
      setError(toApiError(e));
      setBusy(false);
    }
  }

  return (
    <div className={className}>
      <label htmlFor={id} className={cx("block text-xs font-bold", dark ? "text-on-scrub" : "text-muted")}>
        Switch branch
      </label>
      <select
        id={id}
        className={
          dark ? "mt-1 block min-h-11 w-full rounded-control border border-white/20 bg-scrub-deep-2 px-2.5 text-sm text-white" : cx(inputClass, "mt-1")
        }
        value={current}
        disabled={busy}
        onChange={(e) => switchTo(e.target.value)}
      >
        {list.map((b) => (
          <option key={b.tenantId} value={b.tenantId}>
            {b.name} ({ROLE_LABELS[b.role] ?? b.role.toLowerCase()})
          </option>
        ))}
      </select>
      {error && <p className={cx("mt-1 text-xs", dark ? "text-white" : "text-arterial-dark")}>{error.message}</p>}
    </div>
  );
}
