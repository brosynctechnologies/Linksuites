import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  output: "standalone",
  // No "X-Powered-By: Next.js" on responses: it only tells scanners what to try.
  poweredByHeader: false,
  cacheComponents: true,
  partialPrefetching: true,
  // The whole console is client-rendered behind a session guard, so only segments that opt in with `instant` are checked.
  experimental: { instantInsights: { validationLevel: "manual-warning" } },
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
