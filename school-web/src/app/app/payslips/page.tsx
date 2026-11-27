"use client";

import { downloadFile } from "@/lib/api";
import { useAction } from "@/lib/mutate";
import { useApi } from "@/lib/use-api";
import type { PayslipDto } from "@/lib/types/operations";
import { ApiErrorView, Button, EmptyState, ErrorBox, PageHeader, PageLoader, RuledSheet, ruledRowClass } from "@/components/ui";
import { money } from "../fees/fees-shared";

/** Every member's own payslips from finalised payroll runs. Nobody else's pay is shown here. */
export default function MyPayslipsPage() {
  const slips = useApi<PayslipDto[]>("/api/school/my-payslips");
  const action = useAction();
  return (
    <div className="min-w-0 space-y-4">
      <PageHeader title="My payslips" subtitle="Your pay for each month the school has finalised payroll." />
      <ErrorBox error={action.error} />
      {slips.error && <ApiErrorView error={slips.error} onRetry={slips.reload} />}
      {!slips.data && !slips.error && <PageLoader />}
      {slips.data && slips.data.length === 0 && <EmptyState title="No payslips yet" text="Payslips show here once the school finalises payroll for a month." />}
      {slips.data && slips.data.length > 0 && (
        <RuledSheet label="Payslips" template="minmax(0,1fr) 9rem 9rem auto" head={[{ label: "Month" }, { label: "Gross", align: "right" }, { label: "Net pay", align: "right" }, { label: "" }]}>
          {slips.data.map((p) => (
            <li key={p.id} className={ruledRowClass}>
              <span className="font-bold text-ink">{p.label}</span>
              <span className="tnum hidden text-right text-sm md:block">{money(p.grossMinor)}</span>
              <span className="tnum text-sm md:text-right">{money(p.netMinor)}</span>
              <span className="flex justify-end">
                <Button
                  variant="secondary"
                  className="px-3"
                  loading={action.busy}
                  onClick={() => action.run(() => downloadFile(`/api/school/my-payslips/${p.id}.pdf`, `payslip-${p.year}-${String(p.month).padStart(2, "0")}.pdf`))}
                >
                  Download PDF
                </Button>
              </span>
            </li>
          ))}
        </RuledSheet>
      )}
    </div>
  );
}
