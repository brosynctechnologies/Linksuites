"use client";

import Link from "next/link";
import { AuthenticatorPanel } from "@/components/authenticator";
import { RequireArea } from "@/components/console";
import { PageHeader, Panel, linkClass } from "@/components/ui";

export default function SecurityPage() {
  return (
    <RequireArea area="account">
      <PageHeader title="Security" subtitle="How you sign in to the admin console after your password." />
      <div className="grid items-start gap-4 lg:grid-cols-2">
        <AuthenticatorPanel />
        <Panel title="If you lose your phone">
          <div className="space-y-2 text-sm">
            <p>Sign in with one of your recovery codes, then set the app up again on your new phone.</p>
            <p>No recovery codes either? Ask another super admin to reset your authenticator app on the Admins page. You then sign in with an emailed code.</p>
            <p>
              <Link href="/account" className={linkClass}>
                Back to your account
              </Link>
            </p>
          </div>
        </Panel>
      </div>
    </RequireArea>
  );
}
