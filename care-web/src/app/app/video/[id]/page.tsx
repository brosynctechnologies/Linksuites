"use client";

import Link from "next/link";
import { useParams } from "next/navigation";
import { useCare } from "@/lib/care-me";
import { canJoinVideo } from "@/lib/roles";
import type { VideoJoinDto } from "@/lib/types/theatre";
import { useClinicalRead } from "@/components/emergency-reason";
import { VideoCall } from "@/components/video-call";
import { ApiErrorView, NoAccess, PageHeader, PageLoader, buttonClass } from "@/components/ui";

/**
 * Wave 4: the doctor's side of a video consultation. Joining checks the patient in (a visit, billed as usual), so the consultation note,
 * prescriptions and tests are written from the visit as for any patient.
 */
export default function VideoConsultationPage() {
  const { id } = useParams<{ id: string }>();
  const { access } = useCare();
  const allowed = canJoinVideo(access);
  const join = useClinicalRead<VideoJoinDto>(allowed ? `/api/care/appointments/${encodeURIComponent(id)}/video/join` : null, "POST");
  const { gate } = join;

  if (!allowed) return <NoAccess text="Video consultations are joined by the appointment's doctor." />;
  if (gate.kind === "loading" || gate.kind === "reason") return <PageLoader />;
  if (gate.kind === "error") return <ApiErrorView error={gate.error} onRetry={join.reload} />;
  const data = gate.data;

  return (
    <div className="space-y-4">
      <PageHeader
        back="/app/appointments"
        title="Video consultation"
        action={
          data.visitId && (
            <Link href={`/app/visits/${data.visitId}/consultation`} target="_blank" className={buttonClass("secondary")}>
              Open the consultation note
            </Link>
          )
        }
      />
      <VideoCall join={data} />
    </div>
  );
}
