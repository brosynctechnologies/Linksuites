/**
 * Security pass: headers for this app's own server-side reads of the public API. Every visitor's page render reaches the API from this
 * container's IP, so the API exempts renders that carry the shared secret (INTERNAL_RENDER_KEY, server-only: never NEXT_PUBLIC_) from
 * its per-IP limit on public reads. With the variable unset no header is sent and renders are limited like any other caller.
 */
export function internalRenderHeaders(): Record<string, string> {
  const key = process.env.INTERNAL_RENDER_KEY?.trim();
  return key ? { "X-Internal-Render": key } : {};
}
