"use client";

import Link from "next/link";
import { useParams, useRouter } from "next/navigation";
import { useEffect, useRef, useState, type FormEvent } from "react";
import { api, ApiError, toApiError } from "@/lib/api";
import { setAuth } from "@/lib/auth";
import { ROLE_DESCRIPTIONS, toRole } from "@/lib/permissions";
import type { AuthResponse, PublicInviteDto } from "@/lib/types";
import { AuthShell } from "@/components/auth-shell";
import { useFocusFirstInvalid } from "@/components/form-focus";
import { Button, ErrorBox, Input, Notice, PageLoader, buttonClass } from "@/components/ui";

/** Public page behind the invite email link: shows the invite and lets the person join (no sign-in needed). */
export function AcceptInvite() {
  const { token } = useParams<{ token: string }>();
  const [invite, setInvite] = useState<PublicInviteDto | null>(null);
  const [loadError, setLoadError] = useState<ApiError | null>(null);

  useEffect(() => {
    const ctrl = new AbortController();
    api<PublicInviteDto>(`/api/public/invites/${encodeURIComponent(token)}`, { auth: false, signal: ctrl.signal }).then(setInvite, (e) => {
      if (!ctrl.signal.aborted) setLoadError(toApiError(e));
    });
    return () => ctrl.abort();
  }, [token]);

  if (loadError) {
    return (
      <AuthShell title="Invite not found">
        <p className="text-sm text-slate-600">
          {loadError.status === 404 ? "This invite link isn't valid. It may have been cancelled." : loadError.message}
        </p>
        <Link href="/login" className={buttonClass("secondary", "mt-4 w-full")}>
          Go to log in
        </Link>
      </AuthShell>
    );
  }

  if (!invite) return <PageLoader />;

  if (invite.expired) {
    return (
      <AuthShell title="This invite has expired">
        <p className="text-sm text-slate-600">
          Invites are valid for 7 days. Ask someone at <strong>{invite.businessName}</strong> to send you a new one.
        </p>
      </AuthShell>
    );
  }

  const role = toRole(invite.role);
  return (
    <AuthShell
      title={`Join ${invite.businessName}`}
      subtitle={
        <>
          You&apos;ve been invited as <strong>{invite.role}</strong>
          {role && <span className="block text-xs text-slate-500">{ROLE_DESCRIPTIONS[role]}</span>}
        </>
      }
    >
      <AcceptForm token={token} invite={invite} />
    </AuthShell>
  );
}

function AcceptForm({ token, invite }: { token: string; invite: PublicInviteDto }) {
  const router = useRouter();
  const [fullName, setFullName] = useState("");
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const formRef = useRef<HTMLFormElement>(null);
  useFocusFirstInvalid(formRef, error);

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!invite.hasAccount) {
      const missing: Record<string, string[]> = {};
      if (!fullName.trim()) missing.fullName = ["Enter your full name."];
      if (password.length < 10) missing.password = ["Password must be at least 10 characters."];
      if (Object.keys(missing).length > 0) return setError(new ApiError(400, { detail: "Some details are missing:", errors: missing }));
    }
    setBusy(true);
    setError(null);
    try {
      const body = invite.hasAccount ? { password } : { fullName: fullName.trim(), password };
      const res = await api<AuthResponse>(`/api/auth/invites/${encodeURIComponent(token)}/accept`, { method: "POST", body, auth: false });
      setAuth(res);
      router.replace("/app");
    } catch (err) {
      setError(toApiError(err));
      setBusy(false);
    }
  }

  return (
    <form ref={formRef} onSubmit={submit} className="space-y-4" noValidate>
      <Input label="Email" type="email" value={invite.email} readOnly disabled />
      {invite.hasAccount ? (
        <Notice>You already have an account. Enter your password to join.</Notice>
      ) : (
        <Input
          label="Full name"
          autoComplete="name"
          required
          value={fullName}
          onChange={(e) => setFullName(e.target.value)}
          error={error?.field("fullName")}
        />
      )}
      <Input
        label={invite.hasAccount ? "Password" : "Create a password"}
        type="password"
        autoComplete={invite.hasAccount ? "current-password" : "new-password"}
        required
        minLength={invite.hasAccount ? undefined : 8}
        hint={invite.hasAccount ? undefined : "At least 10 characters."}
        value={password}
        onChange={(e) => setPassword(e.target.value)}
        error={error?.field("password")}
      />
      <ErrorBox error={error} />
      <Button type="submit" loading={busy} className="w-full">
        {invite.hasAccount ? "Sign in to join" : "Create account & join"}
      </Button>
    </form>
  );
}
