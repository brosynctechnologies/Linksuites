"use client";

import { useState, type FormEvent } from "react";
import { api, toApiError, type ApiError } from "@/lib/api";
import { stamp } from "@/lib/format";
import { applyMe } from "@/lib/session";
import type { AuthenticatorSetup, AuthenticatorStatus, PlatformMe, RecoveryCodes } from "@/lib/types";
import { useApi } from "@/lib/use-api";
import { useToast } from "./toast";
import { Button, ErrorPanel, Facts, Input, Loading, Mono, Panel, StatusBadge } from "./ui";

const BASE = "/api/platform/account/authenticator";

/** A 6-digit code field (the app's current code). */
function AppCodeField({ value, onChange, error, label = "Code from the app" }: { value: string; onChange: (v: string) => void; error?: string; label?: string }) {
  return (
    <Input
      label={label}
      inputMode="numeric"
      autoComplete="one-time-code"
      maxLength={6}
      value={value}
      onChange={(e) => onChange(e.target.value.replace(/\D/g, "").slice(0, 6))}
      error={error}
      className="tnum font-mono tracking-widest"
    />
  );
}

/** Recovery codes, shown once: copy or download them before leaving. */
export function RecoveryCodesList({ codes, onDone, doneLabel = "I've saved them" }: { codes: string[]; onDone: () => void; doneLabel?: string }) {
  const toast = useToast();
  const text = codes.join("\n");
  return (
    <div className="space-y-3">
      <p className="text-sm">
        Save these recovery codes somewhere safe (a password manager, or printed). Each signs you in once if you lose your phone. They are shown only now.
      </p>
      <ul className="grid grid-cols-2 gap-x-6 gap-y-1 rounded-control border border-line bg-concrete px-4 py-3 font-mono text-sm" aria-label="Recovery codes">
        {codes.map((c) => (
          <li key={c}>{c}</li>
        ))}
      </ul>
      <div className="flex flex-wrap gap-2">
        <Button
          variant="secondary"
          onClick={async () => {
            try {
              await navigator.clipboard.writeText(text);
              toast("Recovery codes copied");
            } catch {
              toast("Couldn't copy. Select the codes and copy them.");
            }
          }}
        >
          Copy
        </Button>
        <a
          className="inline-flex min-h-10 items-center justify-center rounded-control border border-line bg-surface px-3.5 text-sm font-medium hover:bg-concrete-2"
          href={`data:text/plain;charset=utf-8,${encodeURIComponent(`LinkSuite Admin recovery codes\n\n${text}\n`)}`}
          download="linksuite-admin-recovery-codes.txt"
        >
          Download
        </a>
        <Button className="ml-auto" onClick={onDone}>
          {doneLabel}
        </Button>
      </div>
    </div>
  );
}

/**
 * Set-up: a new secret as a QR code (drawn by the API, no outside service) and as text to type in, then a current code from the app to
 * switch it on, then the recovery codes. `onDone` runs once the codes have been seen.
 */
export function AuthenticatorSetupFlow({ onDone, onCancel }: { onDone: () => void; onCancel?: () => void }) {
  const [setup, setSetup] = useState<AuthenticatorSetup | null>(null);
  const [codes, setCodes] = useState<string[] | null>(null);
  const [code, setCode] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  async function start() {
    setBusy(true);
    setError(null);
    try {
      setSetup(await api<AuthenticatorSetup>(`${BASE}/setup`, { method: "POST", body: {} }));
      setCode("");
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  async function confirm(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const res = await api<RecoveryCodes>(`${BASE}/confirm`, { method: "POST", body: { code } });
      setSetup(null); // the secret leaves the page once it's on
      setCodes(res.recoveryCodes);
    } catch (err) {
      setError(toApiError(err));
      setCode("");
    } finally {
      setBusy(false);
    }
  }

  if (codes) return <RecoveryCodesList codes={codes} onDone={onDone} />;

  if (!setup)
    return (
      <div className="space-y-3">
        <p className="text-sm">
          Use an authenticator app such as Google Authenticator, Microsoft Authenticator or 1Password. Once it&apos;s on, you sign in with the app&apos;s
          6-digit code instead of an emailed one.
        </p>
        {error && <ErrorPanel error={error} />}
        <div className="flex gap-2">
          <Button onClick={start} loading={busy}>
            Set up an authenticator app
          </Button>
          {onCancel && (
            <Button variant="ghost" onClick={onCancel}>
              Cancel
            </Button>
          )}
        </div>
      </div>
    );

  return (
    <form onSubmit={confirm} className="space-y-4" noValidate>
      <ol className="list-decimal space-y-3 pl-5 text-sm">
        <li>
          In the app, add an account and scan this QR code.
          {/* An SVG drawn by the API, shown through a data: URL so no markup is injected into the page. */}
          <img
            src={`data:image/svg+xml;charset=utf-8,${encodeURIComponent(setup.qrSvg)}`}
            alt="QR code for setting up LinkSuite Admin in an authenticator app"
            width={200}
            height={200}
            className="mt-2 rounded-control border border-line bg-white p-2"
          />
        </li>
        <li>
          Can&apos;t scan? Choose &quot;Enter a setup key&quot; and type this key (time-based):
          <Mono className="mt-1 block text-sm break-all select-all">{setup.secret.replace(/(.{4})/g, "$1 ").trim()}</Mono>
        </li>
        <li>Enter the 6-digit code the app now shows.</li>
      </ol>
      <AppCodeField value={code} onChange={setCode} error={error?.field("code")} />
      {error && !error.field("code") && <ErrorPanel error={error} />}
      <div className="flex gap-2">
        <Button type="submit" loading={busy} disabled={code.length !== 6}>
          Turn on
        </Button>
        <Button variant="ghost" onClick={() => (onCancel ? onCancel() : setSetup(null))}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

/** Asks for a current code from the app, then runs `action` with it. */
function CodeAction({
  label,
  help,
  danger,
  onSubmit,
  onCancel,
}: {
  label: string;
  help: string;
  danger?: boolean;
  onSubmit: (code: string) => Promise<void>;
  onCancel: () => void;
}) {
  const [code, setCode] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);
  return (
    <form
      className="space-y-3 rounded-control border border-line p-3"
      noValidate
      onSubmit={async (e) => {
        e.preventDefault();
        setBusy(true);
        setError(null);
        try {
          await onSubmit(code);
        } catch (err) {
          setError(toApiError(err));
          setCode("");
        } finally {
          setBusy(false);
        }
      }}
    >
      <p className="text-sm">{help}</p>
      <AppCodeField value={code} onChange={setCode} error={error?.field("code")} />
      {error && !error.field("code") && <ErrorPanel error={error} />}
      <div className="flex gap-2">
        <Button type="submit" variant={danger ? "danger" : "primary"} loading={busy} disabled={code.length !== 6}>
          {label}
        </Button>
        <Button variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

async function refreshMe() {
  try {
    applyMe(await api<PlatformMe>("/api/platform/me"));
  } catch {
    /* the regular /me check catches up */
  }
}

/** The Security page's panel: whether the app is on, and setting it up, new recovery codes and turning it off. */
export function AuthenticatorPanel() {
  const toast = useToast();
  const { data, error, reload } = useApi<AuthenticatorStatus>(BASE);
  const [mode, setMode] = useState<"idle" | "setup" | "regenerate" | "disable">("idle");
  const [fresh, setFresh] = useState<string[] | null>(null);

  function done() {
    setMode("idle");
    setFresh(null);
    reload();
    void refreshMe();
  }

  return (
    <Panel title="Authenticator app">
      {error && <ErrorPanel error={error} onRetry={reload} />}
      {!data && !error && <Loading />}
      {data && fresh && <RecoveryCodesList codes={fresh} onDone={done} />}
      {data && !fresh && !data.enabled && (
        <div className="space-y-3">
          <p className="text-sm">
            <StatusBadge tone="wait">Off</StatusBadge> <span className="ml-1">You sign in with a code we email you.</span>
          </p>
          {data.required && <p className="text-sm font-medium">Every admin must use an authenticator app. Set one up to use the console.</p>}
          <AuthenticatorSetupFlow onDone={done} />
        </div>
      )}
      {data && !fresh && data.enabled && (
        <div className="space-y-4">
          <Facts
            items={[
              { label: "Status", value: <StatusBadge tone="ok">On</StatusBadge> },
              { label: "Since", value: data.enabledAt ? stamp(data.enabledAt) : "—" },
              { label: "Recovery codes left", value: <span className="tnum">{data.recoveryCodesLeft} of 10</span> },
            ]}
          />
          {data.recoveryCodesLeft <= 3 && <p className="text-sm font-medium text-wait">You&apos;re running low on recovery codes. Make new ones.</p>}
          {mode === "idle" && (
            <div className="flex flex-wrap gap-2">
              <Button variant="secondary" onClick={() => setMode("regenerate")}>
                New recovery codes
              </Button>
              <Button
                variant="secondary"
                onClick={() => setMode("disable")}
                disabled={data.required}
                title={data.required ? "Every admin must use an authenticator app. A super admin can reset yours to move it to a new app." : undefined}
              >
                Turn off
              </Button>
            </div>
          )}
          {mode === "regenerate" && (
            <CodeAction
              label="Make new codes"
              help="Your current recovery codes stop working. Enter the code your app shows now."
              onCancel={() => setMode("idle")}
              onSubmit={async (code) => {
                const res = await api<RecoveryCodes>(`${BASE}/recovery-codes`, { method: "POST", body: { code } });
                setMode("idle");
                setFresh(res.recoveryCodes);
              }}
            />
          )}
          {mode === "disable" && (
            <CodeAction
              label="Turn off"
              danger
              help="You'll sign in with an emailed code again, and your recovery codes stop working. Enter the code your app shows now."
              onCancel={() => setMode("idle")}
              onSubmit={async (code) => {
                await api(`${BASE}/disable`, { method: "POST", body: { code } });
                toast("Authenticator app turned off");
                done();
              }}
            />
          )}
        </div>
      )}
    </Panel>
  );
}
