import type { ReactNode, SVGProps } from "react";

type P = SVGProps<SVGSVGElement>;

function Svg({ children, ...props }: P & { children: ReactNode }) {
  return (
    <svg
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={2}
      strokeLinecap="round"
      strokeLinejoin="round"
      width={20}
      height={20}
      aria-hidden="true"
      {...props}
    >
      {children}
    </svg>
  );
}

export const LibraryIcon = (p: P) => (
  <Svg {...p}>
    <path d="M4 19.5V5a2 2 0 0 1 2-2h13v16H6a2 2 0 0 0-2 2" />
    <path d="M4 19.5A2 2 0 0 0 6 21h13" />
    <path d="M9 7h6" />
  </Svg>
);

export const BusIcon = (p: P) => (
  <Svg {...p}>
    <rect x="4" y="3" width="16" height="14" rx="2" />
    <path d="M4 11h16M8 21v-4M16 21v-4" />
  </Svg>
);

export const HostelIcon = (p: P) => (
  <Svg {...p}>
    <path d="M3 20V9l9-5 9 5v11" />
    <path d="M7 20v-5h10v5M7 15v-2h4v2" />
  </Svg>
);

export const PayrollIcon = (p: P) => (
  <Svg {...p}>
    <rect x="3" y="6" width="18" height="12" rx="2" />
    <circle cx="12" cy="12" r="2.5" />
  </Svg>
);
