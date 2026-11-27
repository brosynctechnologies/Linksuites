"use client";

import { useState } from "react";
import { SearchField } from "@/components/ui";
import { qs, useApi } from "@/lib/use-api";
import { useDebounced } from "@/lib/use-debounced";
import type { StudentDto } from "@/lib/types";

export interface PickedStudent {
  id: string;
  name: string;
  detail: string;
}

/** Find an active student by name or admission number (leadership reads every student). */
export function StudentPicker({ id, value, onChange }: { id: string; value: PickedStudent | null; onChange: (s: PickedStudent | null) => void }) {
  const [q, setQ] = useState("");
  const search = useDebounced(q);
  const found = useApi<StudentDto[]>(!value && search.trim().length >= 2 ? `/api/school/students${qs({ q: search.trim(), status: "Active", take: 10 })}` : null);
  if (value)
    return (
      <p className="text-sm">
        Student: <span className="font-bold">{value.name}</span> <span className="text-muted">{value.detail}</span>{" "}
        <button type="button" className="text-blazer underline underline-offset-2" onClick={() => onChange(null)}>
          Change
        </button>
      </p>
    );
  return (
    <div className="space-y-1">
      <SearchField id={id} label="Find the student" value={q} onChange={setQ} placeholder="Name or admission number" />
      {found.data && found.data.length === 0 && <p className="text-sm text-muted">No student matches.</p>}
      <ul className="space-y-1">
        {(found.data ?? []).map((s) => (
          <li key={s.id}>
            <button
              type="button"
              className="w-full rounded-control px-3 py-2 text-left text-sm hover:bg-slate-50"
              onClick={() => onChange({ id: s.id, name: s.fullName, detail: s.admissionNo })}
            >
              <span className="font-bold">{s.fullName}</span> <span className="text-muted">{s.admissionNo}</span>
            </button>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** "06:45" or empty. */
export function timeOrNull(text: string): string | null {
  return text.trim() === "" ? null : text.trim();
}
