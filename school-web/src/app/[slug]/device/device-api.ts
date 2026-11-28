import { ApiError } from "@/lib/api";
import { API_URL, STORAGE_PREFIX } from "@/lib/config";
import type { ProblemDetails } from "@/lib/types";

/** The class device's own credential: kept on this device only, sent in a header (never as a bearer token). */
const DEVICE_KEY = `${STORAGE_PREFIX}classDevice`;
/** The pupil signed in on this device: for this tab only. */
const PUPIL_KEY = `${STORAGE_PREFIX}classDevicePupil`;

function read(storage: () => Storage, key: string): string | null {
  try {
    return storage().getItem(key);
  } catch {
    return null;
  }
}

function write(storage: () => Storage, key: string, value: string | null) {
  try {
    if (value === null) storage().removeItem(key);
    else storage().setItem(key, value);
  } catch {
    // Private mode or blocked storage: the device works until the page is closed.
  }
}

export const deviceToken = () => read(() => window.localStorage, DEVICE_KEY);
export const setDeviceToken = (token: string | null) => write(() => window.localStorage, DEVICE_KEY, token);
export const pupilToken = () => read(() => window.sessionStorage, PUPIL_KEY);
export const setPupilToken = (token: string | null) => write(() => window.sessionStorage, PUPIL_KEY, token);

/** Calls a class device route with the device's token, and the pupil's when signed in. Throws {@link ApiError}. */
export async function deviceCall<T>(path: string, opts: { method?: "GET" | "POST"; body?: unknown; pupil?: boolean } = {}): Promise<T> {
  const headers: Record<string, string> = { Accept: "application/json" };
  const device = deviceToken();
  if (device) headers["X-Class-Device"] = device;
  const pupil = opts.pupil ? pupilToken() : null;
  if (pupil) headers["X-Pupil-Session"] = pupil;
  if (opts.body !== undefined) headers["Content-Type"] = "application/json";
  let res: Response;
  try {
    res = await fetch(`${API_URL}${path}`, { method: opts.method ?? "GET", headers, body: opts.body === undefined ? undefined : JSON.stringify(opts.body) });
  } catch {
    throw new ApiError(0);
  }
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  const json: unknown = text ? JSON.parse(text) : undefined;
  if (!res.ok) throw new ApiError(res.status, (json ?? {}) as ProblemDetails);
  return json as T;
}

/** The device token is gone, ended or run out: set the device up again. */
export function isDeviceGone(e: unknown): boolean {
  return e instanceof ApiError && e.status === 401 && !!e.detail?.startsWith("This device is not signed in");
}
