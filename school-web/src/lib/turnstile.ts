/**
 * Cloudflare Turnstile bot check: a tiny module store shared by the `<Turnstile />` widget and `api()`.
 *
 * - The public config (`GET /api/public/bot-protection`) is fetched once per page load; any failure means "off".
 * - The widget stores its latest token here; `api()` sends it as `X-Turnstile-Token` on protected routes
 *   (`isTurnstilePath`) and resets the widget after each one, since tokens are single-use.
 * - A failed login answers `botCheckRequired: true`; from then on login forms render the widget too.
 */

const API_URL = (process.env.NEXT_PUBLIC_API_URL || "http://localhost:5080").replace(/\/+$/, "");

export interface BotProtectionConfig {
  enabled: boolean;
  siteKey: string | null;
}

const DISABLED: BotProtectionConfig = { enabled: false, siteKey: null };

let config: BotProtectionConfig | null = null;
let configPromise: Promise<BotProtectionConfig> | null = null;
let token: string | null = null;
let botCheckRequired = false;
/** Mounted widgets: "pending" until a token arrives, "error" when Cloudflare can't run (e.g. a custom domain). */
const widgets = new Map<string, "pending" | "ready" | "error">();
const listeners = new Set<() => void>();
const tokenWaiters = new Set<() => void>();

function emit() {
  for (const l of listeners) l();
}

function wakeTokenWaiters() {
  for (const w of tokenWaiters) w();
  tokenWaiters.clear();
}

/** Fetch the public config once per page load (cached promise; failure = disabled). */
export function loadTurnstileConfig(): Promise<BotProtectionConfig> {
  if (typeof window === "undefined") return Promise.resolve(DISABLED);
  configPromise ??= fetch(`${API_URL}/api/public/bot-protection`, { headers: { Accept: "application/json" } })
    .then((res) => (res.ok ? (res.json() as Promise<Partial<BotProtectionConfig> | null>) : null))
    .then((c): BotProtectionConfig => (c?.enabled && c.siteKey ? { enabled: true, siteKey: c.siteKey } : DISABLED))
    .catch(() => DISABLED)
    .then((c) => {
      config = c;
      emit();
      return c;
    });
  return configPromise;
}

/** For useSyncExternalStore: subscribing also starts the config fetch. */
export function subscribeTurnstile(listener: () => void) {
  listeners.add(listener);
  void loadTurnstileConfig();
  return () => {
    listeners.delete(listener);
  };
}

/** The loaded config, or null while it is still loading. */
export function getTurnstileConfig(): BotProtectionConfig | null {
  return config;
}

export function getBotCheckRequired(): boolean {
  return botCheckRequired;
}

export function setBotCheckRequired(value = true) {
  if (botCheckRequired === value) return;
  botCheckRequired = value;
  emit();
}

/** Called by the widget. */
export function registerTurnstileWidget(id: string) {
  widgets.set(id, "pending");
}

export function unregisterTurnstileWidget(id: string) {
  widgets.delete(id);
  wakeTokenWaiters();
}

export function setTurnstileToken(id: string, value: string | null, state?: "pending" | "error") {
  token = value;
  if (widgets.has(id)) widgets.set(id, value ? "ready" : (state ?? "pending"));
  wakeTokenWaiters();
}

/** Returns the latest token and clears it (tokens are single-use). */
export function takeTurnstileToken(): string | null {
  const t = token;
  token = null;
  return t;
}

/** Clears the token and asks every mounted widget for a fresh one. */
export function resetTurnstile() {
  token = null;
  if (typeof window === "undefined") return;
  for (const [id, state] of widgets) {
    if (state === "ready") widgets.set(id, "pending");
    try {
      window.turnstile?.reset(id);
    } catch {
      // The widget is gone: nothing to reset.
    }
  }
}

/** Waits (briefly) for a token while a mounted widget is still working on one. */
async function waitForToken(timeoutMs: number): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (!token && [...widgets.values()].includes("pending") && Date.now() < deadline) {
    await new Promise<void>((resolve) => {
      const wake = () => {
        clearTimeout(timer);
        resolve();
      };
      const timer = setTimeout(() => {
        tokenWaiters.delete(wake);
        resolve();
      }, deadline - Date.now());
      tokenWaiters.add(wake);
    });
  }
}

const PROTECTED: RegExp[] = [
  /^\/api\/auth\/(signup|login)$/,
  /^\/api\/auth\/(learner|parent|patient|seeker)\/(signup|login)$/,
  /^\/api\/auth\/otp\/request$/,
  /^\/api\/auth\/password\/forgot$/,
  /^\/api\/public\/book\/[^/]+\/bookings$/,
  /^\/api\/public\/bookings\/[^/]+\/review$/,
  /^\/api\/public\/stores\/[^/]+\/orders$/,
  /^\/api\/listings\/[^/]+\/(report|enquiries)$/,
  /^\/api\/projects\/[^/]+\/enquiries$/,
  /^\/api\/school-demo-requests$/,
  /^\/api\/school\/[^/]+\/student-login$/,
];

/** True for the API routes that read `X-Turnstile-Token` (protected forms and logins). */
export function isTurnstilePath(path: string): boolean {
  const p = path.split("?")[0].split("#")[0];
  return PROTECTED.some((r) => r.test(p));
}

/** Adds `X-Turnstile-Token` for a protected route when a token is (or soon becomes) available. */
export async function addTurnstileHeader(path: string, headers: Record<string, string>): Promise<void> {
  if (!isTurnstilePath(path) || !config?.enabled) return;
  await waitForToken(5000);
  const t = takeTurnstileToken();
  if (t) headers["X-Turnstile-Token"] = t;
}

/** After every protected request (success or not): a fresh widget token for the next submit. */
export function resetTurnstileAfter(path: string) {
  if (isTurnstilePath(path)) resetTurnstile();
}

/**
 * On an error response: a failed login's `botCheckRequired: true` makes login forms show the widget;
 * `bot_check_failed` resets it (the API's detail, "Please complete the check and try again.", is the shown message).
 */
export function noteTurnstileProblem(problem: unknown) {
  if (!problem || typeof problem !== "object") return;
  const p = problem as { botCheckRequired?: unknown; code?: unknown; detail?: unknown };
  if (p.code === "bot_check_failed") {
    resetTurnstile();
    if (!p.detail) p.detail = "Please complete the check and try again.";
  }
  if (p.botCheckRequired === true) setBotCheckRequired(true);
}

export interface TurnstileRenderOptions {
  sitekey: string;
  appearance?: "always" | "execute" | "interaction-only";
  callback?: (token: string) => void;
  "expired-callback"?: () => void;
  "error-callback"?: () => void;
}

export interface TurnstileApi {
  render(container: HTMLElement, options: TurnstileRenderOptions): string | undefined;
  reset(widgetId: string): void;
  remove(widgetId: string): void;
}

declare global {
  interface Window {
    turnstile?: TurnstileApi;
  }
}

const SCRIPT_URL = "https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit";
let scriptPromise: Promise<TurnstileApi> | null = null;

/** Loads Cloudflare's script once (a single script tag, shared promise). */
export function loadTurnstileScript(): Promise<TurnstileApi> {
  if (window.turnstile) return Promise.resolve(window.turnstile);
  scriptPromise ??= new Promise<TurnstileApi>((resolve, reject) => {
    const script = document.createElement("script");
    script.src = SCRIPT_URL;
    script.async = true;
    script.defer = true;
    script.onload = () => (window.turnstile ? resolve(window.turnstile) : reject(new Error("Turnstile did not load.")));
    script.onerror = () => reject(new Error("Turnstile did not load."));
    document.head.appendChild(script);
  }).catch((e: unknown) => {
    scriptPromise = null;
    throw e;
  });
  return scriptPromise;
}
