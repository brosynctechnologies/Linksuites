import type { ComponentType, SVGProps } from "react";
import type { Area } from "@/lib/roles";
import type { OverviewDto } from "@/lib/types";
import {
  AlertIcon,
  BadgeIcon,
  BankIcon,
  BookIcon,
  BuildingIcon,
  CardIcon,
  ChatIcon,
  CheckIcon,
  FileIcon,
  FlagIcon,
  GridIcon,
  HomeIcon,
  KeyIcon,
  LayersIcon,
  ListIcon,
  LockIcon,
  MailIcon,
  PinIcon,
  PulseIcon,
  StarIcon,
  TagIcon,
  UserIcon,
  UsersIcon,
} from "./icons";

export type QueueKey = keyof Omit<OverviewDto["queues"], "payoutsMinor">;

export interface NavItem {
  href: string;
  label: string;
  icon: ComponentType<SVGProps<SVGSVGElement>>;
  area: Area;
  queue?: QueueKey;
  exact?: boolean;
}

export interface NavGroup {
  label?: string;
  items: NavItem[];
}

export const NAV: NavGroup[] = [
  {
    items: [
      { href: "/", label: "Overview", icon: GridIcon, area: "overview", exact: true },
      { href: "/businesses", label: "Businesses", icon: BuildingIcon, area: "businesses" },
      { href: "/users", label: "Users", icon: UsersIcon, area: "users" },
    ],
  },
  {
    label: "Moderation",
    items: [
      { href: "/moderation/listings", label: "Listings", icon: HomeIcon, area: "moderation", queue: "listings" },
      { href: "/moderation/projects", label: "Projects", icon: BuildingIcon, area: "moderation" },
      { href: "/moderation/courses", label: "Courses", icon: BookIcon, area: "moderation", queue: "courses" },
      { href: "/moderation/verifications", label: "Verifications", icon: BadgeIcon, area: "moderation", queue: "verifications" },
      { href: "/moderation/reports", label: "Reports", icon: FlagIcon, area: "moderation", queue: "reports" },
      { href: "/moderation/reviews", label: "Reviews", icon: StarIcon, area: "moderation", queue: "reviews" },
      { href: "/moderation/locations", label: "Locations", icon: PinIcon, area: "moderation" },
      { href: "/moderation/categories", label: "Categories", icon: TagIcon, area: "moderation" },
    ],
  },
  {
    label: "PropertyLink",
    items: [
      { href: "/property/banners", label: "Banner ads", icon: CardIcon, area: "moderation" },
      { href: "/property/guides", label: "Guides", icon: FileIcon, area: "moderation" },
      { href: "/property/partners", label: "Partners", icon: UsersIcon, area: "moderation" },
    ],
  },
  {
    label: "Money",
    items: [
      { href: "/money/payments", label: "Payments", icon: CardIcon, area: "money" },
      { href: "/money/payouts", label: "Payouts", icon: BankIcon, area: "money", queue: "payouts" },
      { href: "/money/plans", label: "Plans", icon: LayersIcon, area: "money" },
      { href: "/money/payg", label: "Pay as you go", icon: TagIcon, area: "money" },
      { href: "/money/transfers", label: "Bank transfers", icon: CheckIcon, area: "money" },
      { href: "/sms", label: "SMS", icon: ChatIcon, area: "money" },
      { href: "/money/payment-settings", label: "Payment settings", icon: LockIcon, area: "money" },
    ],
  },
  {
    label: "Growth",
    items: [
      { href: "/campaigns", label: "Email campaigns", icon: MailIcon, area: "admins" },
      { href: "/reports", label: "Reports", icon: FileIcon, area: "money" },
    ],
  },
  {
    items: [
      { href: "/audit", label: "Audit log", icon: ListIcon, area: "audit" },
      { href: "/health", label: "Health", icon: PulseIcon, area: "health" },
      { href: "/errors", label: "Errors", icon: AlertIcon, area: "errors" },
      { href: "/features", label: "Features", icon: LayersIcon, area: "features" },
      { href: "/flags", label: "Feature flags", icon: FlagIcon, area: "flags" },
      { href: "/bot-protection", label: "Bot protection", icon: LockIcon, area: "admins" },
      { href: "/demo", label: "Demo data", icon: GridIcon, area: "admins" },
      { href: "/admins", label: "Admins", icon: KeyIcon, area: "admins" },
      { href: "/account", label: "Your account", icon: UserIcon, area: "account" },
    ],
  },
];

export function isActive(pathname: string, item: NavItem) {
  return item.exact ? pathname === item.href : pathname === item.href || pathname.startsWith(item.href + "/");
}
