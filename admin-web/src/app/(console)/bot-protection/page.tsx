"use client";

import { useState, type FormEvent } from "react";
import { RequireArea } from "@/components/console";
import { useToast } from "@/components/toast";
import { Button, Checkbox, ErrorPanel, Facts, FormErrors, Input, Loading, Mono, PageHeader, Panel, StatusBadge } from "@/components/ui";
import { api, toApiError, type ApiError } from "@/lib/api";
import { stamp } from "@/lib/format";
import type { BotProtectionSettingsDto, SaveBotProtectionSettingsRequest } from "@/lib/types";
import { useApi } from "@/lib/use-api";

const FIELDS = ["enabled", "siteKey", "secretKey"];
const PATH = "/api/platform/settings/bot-protection";

export default function BotProtectionPage() {
  return (
    <RequireArea area="admins">
      <BotProtection />
    </RequireArea>
  );
}

function BotProtection() {
  const { data, error, reload, setData } = useApi<BotProtectionSettingsDto>(PATH);

  return (
    <>
      <PageHeader
        title="Bot protection"
        subtitle={
          <>
            Cloudflare Turnstile checks that a person, not a script, is sending these forms: business and customer sign-up, password reset, email
            code requests, login after a failed attempt, bookings and booking reviews, OrderLink orders (not on custom domains), property enquiries and
            reports, and SchoolLink demo requests. Create the widget in the Cloudflare dashboard (Turnstile → Add widget, hostname{" "}
            <Mono>linksuite.brosync.ng</Mono>, mode Managed) and paste both keys here. If Cloudflare can&apos;t be reached, forms keep working.
          </>
        }
      />
      {error && <ErrorPanel error={error} onRetry={reload} className="mb-4" />}
      {!data && !error && <Loading />}
      {data && <SettingsForm key={data.updatedAt ?? "initial"} settings={data} onSaved={(saved) => setData(() => saved)} />}
    </>
  );
}

function SettingsForm({ settings, onSaved }: { settings: BotProtectionSettingsDto; onSaved: (s: BotProtectionSettingsDto) => void }) {
  const toast = useToast();
  const [enabled, setEnabled] = useState(settings.enabled);
  const [siteKey, setSiteKey] = useState(settings.siteKey ?? "");
  const [secretKey, setSecretKey] = useState("");
  const [localErrors, setLocalErrors] = useState<Record<string, string>>({});
  const [error, setError] = useState<ApiError | null>(null);
  const [busy, setBusy] = useState(false);

  function build(): SaveBotProtectionSettingsRequest | null {
    const errs: Record<string, string> = {};
    if (enabled && !siteKey.trim()) errs.siteKey = "Enter the site key to switch bot protection on.";
    if (enabled && !settings.secretConfigured && !secretKey.trim()) errs.secretKey = "Enter the secret key to switch bot protection on.";
    setLocalErrors(errs);
    if (Object.keys(errs).length) return null;
    return { enabled, siteKey: siteKey.trim() || null, secretKey: secretKey.trim() || null };
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    const body = build();
    if (!body) return;
    setBusy(true);
    try {
      const saved = await api<BotProtectionSettingsDto>(PATH, { method: "PUT", body });
      toast("Bot protection saved");
      onSaved(saved);
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  const fieldError = (k: string) => localErrors[k] ?? error?.field(k);

  return (
    <div className="space-y-4">
      <Panel title="Now">
        <Facts
          items={[
            { label: "Bot protection", value: settings.enabled ? <StatusBadge tone="ok">On</StatusBadge> : <StatusBadge tone="wait">Off</StatusBadge> },
            { label: "Site key", value: settings.siteKey ? <Mono>{settings.siteKey}</Mono> : "Not set" },
            { label: "Secret key", value: settings.secretConfigured ? "Set" : "Not set" },
            {
              label: "Last changed",
              value: settings.updatedAt ? `${stamp(settings.updatedAt)}${settings.updatedByName ? ` by ${settings.updatedByName}` : ""}` : "Not changed since setup",
            },
          ]}
        />
      </Panel>

      <Panel title="Change settings">
        <form onSubmit={submit} className="space-y-5" noValidate>
          <div>
            <Checkbox
              checked={enabled}
              onChange={setEnabled}
              label="Check forms with Cloudflare Turnstile"
              hint="Off: the forms above are sent without a check."
            />
            {fieldError("enabled") && <p className="text-xs font-medium text-stop">{fieldError("enabled")}</p>}
          </div>
          <Input
            label="Site key"
            value={siteKey}
            onChange={(e) => setSiteKey(e.target.value)}
            maxLength={200}
            autoComplete="off"
            spellCheck={false}
            className="font-mono"
            hint="Public: the web apps show it to browsers."
            error={fieldError("siteKey")}
          />
          <Input
            label="Secret key"
            type="password"
            value={secretKey}
            onChange={(e) => setSecretKey(e.target.value)}
            maxLength={200}
            autoComplete="new-password"
            spellCheck={false}
            className="font-mono"
            placeholder="Paste a new secret key to replace it"
            hint={`Secret key: ${settings.secretConfigured ? "set" : "not set"}. It is never shown again; leave this empty to keep it.`}
            error={fieldError("secretKey")}
          />
          <FormErrors error={error} fields={FIELDS} />
          <div className="flex justify-end border-t border-line pt-4">
            <Button type="submit" loading={busy}>
              Save settings
            </Button>
          </div>
        </form>
      </Panel>
    </div>
  );
}
