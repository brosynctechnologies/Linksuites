import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  output: "standalone",
  // No "X-Powered-By: Next.js" on responses: it only tells scanners what to try.
  poweredByHeader: false,
  /* config options here */
  cacheComponents: true,
  // Wave 4 (PWA): the service worker is registered as /sw.js?v=<this>, so each build installs a fresh worker (and drops old caches).
  env: { NEXT_PUBLIC_SW_VERSION: process.env.SW_VERSION || Date.now().toString(36) },
  headers() {
    return Promise.resolve([{ source: "/sw.js", headers: [{ key: "Cache-Control", value: "no-cache" }] }]);
  },
  partialPrefetching: true,
  // Signed-in pages are client-rendered behind a session guard, so only segments that opt in with `instant` are checked.
  experimental: { instantInsights: { validationLevel: "manual-warning" } },
  // Plan prices are never public: the old pricing page sends agents to the plans section of their landing page.
  async redirects() {
    return [{ source: "/pricing", destination: "/for-agents#plans", permanent: true }];
  },
  turbopack: {
    rules: {
      "*.css": {
        loaders: ["@tailwindcss/turbopack"],
        as: "*.css",
      },
    },
  },
};

export default nextConfig;
