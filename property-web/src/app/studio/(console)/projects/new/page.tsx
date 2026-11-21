"use client";

import { PageHeader } from "@/components/ui";
import { ProjectEditor } from "../editor";

export default function NewProjectPage() {
  return (
    <div>
      <PageHeader title="New project" back="/studio/projects" subtitle="Add the details now; photos and the brochure come after the first save." />
      <ProjectEditor project={null} />
    </div>
  );
}
