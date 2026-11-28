"use client";

import { useParams } from "next/navigation";
import { useEffect, useState } from "react";
import { PortalError } from "@/components/portal-parts";
import { PageHeader, PageLoader } from "@/components/ui";
import { VideoCall } from "@/components/video-call";
import { api, toApiError, type ApiError } from "@/lib/api";
import { portalHref, usePortal } from "@/lib/portal";
import type { VideoJoinDto } from "@/lib/types/theatre";

/** Wave 4: the patient's side of a video consultation: the patient's own appointment only, from 10 minutes before it starts. */
export default function PortalVideoPage() {
  const { id } = useParams<{ id: string }>();
  const { patient } = usePortal();
  const [state, setState] = useState<{ key: string; join?: VideoJoinDto; error?: ApiError } | null>(null);
  const [attempt, setAttempt] = useState(0);
  const key = patient ? `${patient.id}/${id}/${attempt}` : null;

  useEffect(() => {
    if (!patient || !key) return;
    let live = true;
    api<VideoJoinDto>(`/api/care-portal/patients/${patient.id}/appointments/${encodeURIComponent(id)}/video/join`, { method: "POST" })
      .then((join) => live && setState({ key, join }))
      .catch((e: unknown) => live && setState({ key, error: toApiError(e) }));
    return () => {
      live = false;
    };
  }, [patient, id, key]);

  const current = state && state.key === key ? state : null;
  return (
    <div className="space-y-4">
      <PageHeader title="Video consultation" back={portalHref("/portal/appointments", patient?.id)} />
      {current?.error && <PortalError error={current.error} onRetry={() => setAttempt((n) => n + 1)} />}
      {!current && <PageLoader />}
      {current?.join && <VideoCall join={current.join} />}
    </div>
  );
}
