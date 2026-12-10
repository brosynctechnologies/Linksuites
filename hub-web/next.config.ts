import type { NextConfig } from "next";

const nextConfig: NextConfig = {
  output: "standalone",
  // No "X-Powered-By: Next.js" on responses: it only tells scanners what to try.
  poweredByHeader: false,
  // Public pages show no prices. Any old pricing link lands on the plans section of the home page.
  redirects() {
    return [{ source: "/pricing", destination: "/#plans", permanent: true }];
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
