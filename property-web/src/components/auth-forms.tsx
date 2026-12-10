"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useState, useSyncExternalStore, type FormEvent, type ReactNode } from "react";
import { api, ApiError, toApiError } from "@/lib/api";
import { setAuth } from "@/lib/auth";
import { PRODUCT } from "@/lib/config";
import type { AgencyKind, AuthResponse } from "@/lib/types";
import { nextPath } from "./auth-shell";
import { ConfirmEmailStep, isSignupPending, isUnconfirmed, type SignupPending } from "./confirm-email";
import { Button, ErrorBox, Input, Notice, useFocusFirstInvalid } from "./ui";
import { cx, linkClass } from "./styles";
import { AgreeTerms } from "@/components/suite/agree-terms";
import { Turnstile } from "@/components/turnstile";

/**
 * Runs a sign-in call, stores the session and moves on (`?next=` or `fallback`). Final fix pass B: a sign-up answers "confirm your email"
 * (`pending`, the address the code went to) and a password login for an unconfirmed sign-up is refused with the API's sentence
 * (`unconfirmed`); the form then shows {@link ConfirmEmailStep}, which ends in `finish`.
 */
function useAuthSubmit(fallback: string) {
  const router = useRouter();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  const [pending, setPending] = useState<string | null>(null);
  const [unconfirmed, setUnconfirmed] = useState<string | null>(null);
  function finish(res: AuthResponse) {
    setAuth(res);
    router.replace(nextPath(fallback));
  }
  async function run(fn: () => Promise<AuthResponse | SignupPending | void>) {
    setBusy(true);
    setError(null);
    try {
      const res = await fn();
      if (isSignupPending(res)) setPending(res.email);
      else if (res) {
        finish(res);
        return;
      }
    } catch (err) {
      if (isUnconfirmed(err)) setUnconfirmed(err.message);
      else setError(toApiError(err));
    }
    setBusy(false);
  }
  return { busy, error, setError, run, finish, pending, setPending, unconfirmed, setUnconfirmed };
}

const noop = () => () => {};
/** A link to the other auth page that keeps `?next=`. */
export function AuthSwitchLink({ href, children }: { href: string; children: ReactNode }) {
  const search = useSyncExternalStore(
    noop,
    () => window.location.search,
    () => "",
  );
  const next = new URLSearchParams(search).get("next");
  return (
    <Link href={next ? `${href}?${new URLSearchParams({ next })}` : href} className={linkClass}>
      {children}
    </Link>
  );
}

// ---------- Seekers ----------

/** Client-side checks as a 400 with one message per field, so the summary lists them and each field is marked. */
function fieldErrors(errors: Record<string, string | false>): ApiError | null {
  const found = Object.entries(errors).filter((e): e is [string, string] => !!e[1]);
  return found.length ? new ApiError(400, { errors: Object.fromEntries(found.map(([k, m]) => [k, [m]])) }) : null;
}

export function SeekerLoginForm() {
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [returned, setReturned] = useState(false);
  const { busy, error, run, finish, unconfirmed, setUnconfirmed } = useAuthSubmit("/me");
  const formRef = useFocusFirstInvalid(error);

  function submit(e: FormEvent) {
    e.preventDefault();
    run(() => api<AuthResponse>("/api/auth/seeker/login", { method: "POST", body: { email: email.trim(), password }, auth: false }));
  }

  if (unconfirmed) {
    return (
      <ConfirmEmailStep
        email={email.trim()}
        password={password}
        confirmPath="/api/auth/seeker/signup/confirm"
        notice={unconfirmed}
        onConfirmed={finish}
        onBack={() => {
          setUnconfirmed(null);
          setReturned(true);
        }}
        backLabel="Back to log in"
      />
    );
  }

  return (
    <form ref={formRef} onSubmit={submit} className="space-y-4">
      <Input
        label="Email"
        type="email"
        autoComplete="email"
        required
        autoFocus={returned}
        value={email}
        onChange={(e) => setEmail(e.target.value)}
        error={error?.field("email")}
      />
      <Input
        label="Password"
        type="password"
        autoComplete="current-password"
        required
        value={password}
        onChange={(e) => setPassword(e.target.value)}
        error={error?.field("password")}
      />
      <p className="-mt-2 text-right text-sm">
        <Link href="/forgot-password" className={linkClass}>
          Forgot password?
        </Link>
      </p>
      <ErrorBox error={error} />
      <Turnstile afterFailure />
      <Button type="submit" loading={busy} className="w-full">
        Log in
      </Button>
    </form>
  );
}

export function SeekerSignupForm() {
  const [form, setForm] = useState({ fullName: "", email: "", password: "" });
  const [returned, setReturned] = useState(false);
  const { busy, error, setError, run, finish, pending, setPending } = useAuthSubmit("/me");
  const formRef = useFocusFirstInvalid(error);
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm((f) => ({ ...f, [k]: e.target.value }));

  function submit(e: FormEvent) {
    e.preventDefault();
    const invalid = fieldErrors({
      fullName: !form.fullName.trim() && "Enter your full name.",
      email: !form.email.trim() && "Enter your email.",
      password: form.password.length < 8 && "Use at least 8 characters for your password.",
    });
    if (invalid) {
      setError(invalid);
      return;
    }
    run(() =>
      api<AuthResponse | SignupPending>("/api/auth/seeker/signup", {
        method: "POST",
        body: { fullName: form.fullName.trim(), email: form.email.trim(), password: form.password },
        auth: false,
      }),
    );
  }

  if (pending) {
    return (
      <ConfirmEmailStep
        email={pending}
        password={form.password}
        confirmPath="/api/auth/seeker/signup/confirm"
        onConfirmed={finish}
        onBack={() => {
          setPending(null);
          setReturned(true);
        }}
        backLabel="Change my details"
      />
    );
  }

  return (
    <form ref={formRef} onSubmit={submit} className="space-y-4" noValidate>
      <Input
        label="Full name"
        autoComplete="name"
        required
        autoFocus={returned}
        value={form.fullName}
        onChange={set("fullName")}
        error={error?.field("fullName")}
      />
      <Input label="Email" type="email" autoComplete="email" required value={form.email} onChange={set("email")} error={error?.field("email")} />
      <Input
        label="Password"
        type="password"
        autoComplete="new-password"
        required
        minLength={8}
        value={form.password}
        onChange={set("password")}
        hint="At least 8 characters."
        error={error?.field("password")}
      />
      <ErrorBox error={error} />
      <AgreeTerms />
      <Turnstile />
      <Button type="submit" loading={busy} className="w-full">
        Create my account
      </Button>
    </form>
  );
}

// ---------- Agencies, agents and landlords ----------

type LoginMode = "password" | "otp-email" | "otp-code";

export function AgencyLoginForm() {
  const [mode, setMode] = useState<LoginMode>("password");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  // After the first switch between password and code, each step's first field takes focus as it appears.
  const [switched, setSwitched] = useState(false);
  const { busy, error, setError, run, finish, unconfirmed, setUnconfirmed } = useAuthSubmit("/studio");

  const switchMode = (m: LoginMode) => {
    setError(null);
    setSwitched(true);
    setMode(m);
  };

  if (unconfirmed) {
    return (
      <ConfirmEmailStep
        email={email.trim()}
        password={password}
        confirmPath="/api/auth/signup/confirm"
        product={PRODUCT}
        notice={unconfirmed}
        onConfirmed={finish}
        onBack={() => {
          setUnconfirmed(null);
          setSwitched(true);
        }}
        backLabel="Back to log in"
      />
    );
  }

  if (mode === "password") {
    return (
      <div className="space-y-4">
        <form
          onSubmit={(e) => {
            e.preventDefault();
            run(() => api<AuthResponse>("/api/auth/login", { method: "POST", body: { email: email.trim(), password, product: PRODUCT }, auth: false }));
          }}
          className="space-y-4"
        >
          <Input label="Email" type="email" autoComplete="email" required autoFocus={switched} value={email} onChange={(e) => setEmail(e.target.value)} />
          <Input label="Password" type="password" autoComplete="current-password" required value={password} onChange={(e) => setPassword(e.target.value)} />
          <p className="-mt-2 text-right text-sm">
            <Link href="/forgot-password" className={linkClass}>
              Forgot password?
            </Link>
          </p>
          <ErrorBox error={error} />
          <Turnstile afterFailure />
          <Button type="submit" loading={busy} className="w-full">
            Log in to the studio
          </Button>
        </form>
        <div className="flex items-center gap-3 text-xs text-muted">
          <span className="h-px flex-1 bg-line" /> or <span className="h-px flex-1 bg-line" />
        </div>
        <Button variant="secondary" className="w-full" onClick={() => switchMode("otp-email")}>
          Email me a code
        </Button>
      </div>
    );
  }

  if (mode === "otp-email") {
    return (
      <form
        onSubmit={(e) => {
          e.preventDefault();
          run(async () => {
            await api("/api/auth/otp/request", { method: "POST", body: { email: email.trim() }, auth: false });
            setSwitched(true);
            setMode("otp-code");
          });
        }}
        className="space-y-4"
      >
        <p className="text-sm text-slate-600">We&apos;ll email you a 6-digit code to log in without a password.</p>
        <Input label="Email" type="email" autoComplete="email" required autoFocus={switched} value={email} onChange={(e) => setEmail(e.target.value)} />
        <ErrorBox error={error} />
        <Turnstile />
        <Button type="submit" loading={busy} className="w-full" disabled={!email}>
          Send code
        </Button>
        <Button variant="ghost" className="w-full" onClick={() => switchMode("password")}>
          Use password instead
        </Button>
      </form>
    );
  }

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        run(() => api<AuthResponse>("/api/auth/otp/verify", { method: "POST", body: { email: email.trim(), code: code.trim(), product: PRODUCT }, auth: false }));
      }}
      className="space-y-4"
    >
      <Notice tone="success">
        If an account exists for <strong>{email}</strong>, a code is on its way.
      </Notice>
      <Input
        label="6-digit code"
        inputMode="numeric"
        autoComplete="one-time-code"
        pattern="[0-9]*"
        maxLength={6}
        required
        autoFocus={switched}
        value={code}
        onChange={(e) => setCode(e.target.value.replace(/\D/g, ""))}
        className="text-center text-lg tracking-[0.4em] tabular-nums"
      />
      <ErrorBox error={error} />
      <Button type="submit" loading={busy} className="w-full" disabled={code.length !== 6}>
        Verify and log in
      </Button>
      <Turnstile />
      <div className="flex justify-between text-sm">
        <button
          type="button"
          className={cx(linkClass, "min-h-11")}
          disabled={busy}
          onClick={() => run(async () => void (await api("/api/auth/otp/request", { method: "POST", body: { email: email.trim() }, auth: false })))}
        >
          Resend code
        </button>
        <button type="button" className="min-h-11 text-slate-600 hover:text-asphalt" onClick={() => switchMode("password")}>
          Use password
        </button>
      </div>
    </form>
  );
}

const KINDS: { value: AgencyKind; label: string; hint: string; nameLabel: string; placeholder: string }[] = [
  { value: "Agency", label: "An agency", hint: "A firm with several agents.", nameLabel: "Agency name", placeholder: "e.g. Adeyemi Realty" },
  { value: "Agent", label: "A solo agent", hint: "You work on your own.", nameLabel: "Business name", placeholder: "e.g. Tunde Bakare Properties" },
  { value: "Landlord", label: "A landlord", hint: "You let or sell your own property.", nameLabel: "Name shown on listings", placeholder: "e.g. Mrs Okafor's Flats" },
];

export function AgencySignupForm() {
  const [kind, setKind] = useState<AgencyKind>("Agency");
  const [form, setForm] = useState({ fullName: "", email: "", password: "", businessName: "" });
  const [returned, setReturned] = useState(false);
  const { busy, error, setError, run, finish, pending, setPending } = useAuthSubmit("/studio");
  const formRef = useFocusFirstInvalid(error);
  const set = (k: keyof typeof form) => (e: { target: { value: string } }) => setForm((f) => ({ ...f, [k]: e.target.value }));
  const current = KINDS.find((k) => k.value === kind)!;

  function submit(e: FormEvent) {
    e.preventDefault();
    const invalid = fieldErrors({
      businessName: !form.businessName.trim() && `Enter the ${current.nameLabel.toLowerCase()}.`,
      fullName: !form.fullName.trim() && "Enter your full name.",
      email: !form.email.trim() && "Enter your email.",
      password: form.password.length < 8 && "Use at least 8 characters for your password.",
    });
    if (invalid) {
      setError(invalid);
      return;
    }
    run(() =>
      api<AuthResponse | SignupPending>("/api/auth/signup", {
        method: "POST",
        body: {
          fullName: form.fullName.trim(),
          email: form.email.trim(),
          password: form.password,
          country: "NG",
          product: PRODUCT,
          businessName: form.businessName.trim(),
          accountKind: kind,
        },
        auth: false,
      }),
    );
  }

  if (pending) {
    return (
      <ConfirmEmailStep
        email={pending}
        password={form.password}
        confirmPath="/api/auth/signup/confirm"
        product={PRODUCT}
        onConfirmed={finish}
        onBack={() => {
          setPending(null);
          setReturned(true);
        }}
        backLabel="Change my details"
      />
    );
  }

  return (
    <form ref={formRef} onSubmit={submit} className="space-y-4" noValidate>
      <fieldset>
        <legend className="text-sm font-medium text-slate-700">I am</legend>
        <div className="mt-1.5 grid gap-2">
          {KINDS.map((k) => (
            <label
              key={k.value}
              className={cx(
                "flex min-h-11 cursor-pointer items-start gap-3 rounded-control border p-3",
                kind === k.value ? "border-adire bg-adire-wash" : "border-line hover:bg-slate-50",
              )}
            >
              <input
                type="radio"
                name="kind"
                value={k.value}
                checked={kind === k.value}
                onChange={() => setKind(k.value)}
                autoFocus={returned && kind === k.value}
                className="mt-1 accent-[#33309a]"
              />
              <span>
                <span className="block text-sm font-semibold text-asphalt">{k.label}</span>
                <span className="block text-xs text-slate-600">{k.hint}</span>
              </span>
            </label>
          ))}
        </div>
      </fieldset>
      <Input
        label={current.nameLabel}
        autoComplete="organization"
        required
        value={form.businessName}
        onChange={set("businessName")}
        placeholder={current.placeholder}
        error={error?.field("businessName")}
      />
      <Input label="Your full name" autoComplete="name" required value={form.fullName} onChange={set("fullName")} error={error?.field("fullName")} />
      <Input label="Email" type="email" autoComplete="email" required value={form.email} onChange={set("email")} error={error?.field("email")} />
      <Input
        label="Password"
        type="password"
        autoComplete="new-password"
        required
        minLength={8}
        value={form.password}
        onChange={set("password")}
        hint="At least 8 characters. Already searching on PropertyLink? Use the same email and password."
        error={error?.field("password")}
      />
      <ErrorBox error={error} />
      <AgreeTerms />
      <Turnstile />
      <Button type="submit" loading={busy} className="w-full">
        Create my studio
      </Button>
    </form>
  );
}
