"use client";

import type { ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import type { PlayTeaserDto, WordSearchDto } from "@/lib/types/academic";
import { ApiErrorView, Button, EmptyState, Notice, PageHeader, PageLoader, SectionTitle, cx, panelClass } from "@/components/ui";
import { WordSearch } from "@/components/play/word-search";

const PLAY_OFF = "Play is turned off for this school.";

function isPlayOff(error: ApiError | undefined): boolean {
  return !!error && error.status === 404 && (error.code === "play_off" || error.detail === PLAY_OFF);
}

export default function StudentPlayPage() {
  const puzzle = useApi<WordSearchDto>("/api/student/play/word-search");
  const teasers = useApi<PlayTeaserDto[]>("/api/student/play/teasers");
  const off = isPlayOff(puzzle.error) || isPlayOff(teasers.error);

  return (
    <div className="min-w-0 space-y-5">
      <PageHeader title="Play" subtitle="A word search and a few brain teasers. Nothing here counts towards your scores." />
      {off ? (
        <Notice>{PLAY_OFF} Ask your teacher if you think it should be on.</Notice>
      ) : (
        <>
          <section className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")} aria-labelledby="word-search">
            <SectionTitle
              id="word-search"
              action={
                <Button variant="secondary" onClick={puzzle.reload} loading={puzzle.loading && !!puzzle.data}>
                  New puzzle
                </Button>
              }
            >
              Word search
            </SectionTitle>
            {puzzle.error && <ApiErrorView error={puzzle.error} onRetry={puzzle.reload} />}
            {!puzzle.data && !puzzle.error && <PageLoader label="Making a puzzle…" />}
            {puzzle.data && <WordSearch key={puzzle.data.grid.map((row) => row.join("")).join("|")} puzzle={puzzle.data} />}
          </section>

          <section className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")} aria-labelledby="teasers">
            <SectionTitle
              id="teasers"
              action={
                <Button variant="secondary" onClick={teasers.reload} loading={teasers.loading && !!teasers.data}>
                  Other teasers
                </Button>
              }
            >
              Brain teasers
            </SectionTitle>
            {teasers.error && <ApiErrorView error={teasers.error} onRetry={teasers.reload} />}
            {!teasers.data && !teasers.error && <PageLoader />}
            {teasers.data && teasers.data.length === 0 && (
              <EmptyState title="No teasers yet" text="When your teachers add brain teasers, a few show here each time." />
            )}
            {teasers.data && teasers.data.length > 0 && (
              <ol className="min-w-0 list-decimal space-y-2 pl-5 text-sm text-slate-800">
                {teasers.data.map((t) => (
                  <li key={t.id} className="break-words whitespace-pre-line">
                    {t.prompt}
                  </li>
                ))}
              </ol>
            )}
            {teasers.data && teasers.data.length > 0 && <p className="text-xs text-muted">Talk it over with a classmate or your teacher.</p>}
          </section>
        </>
      )}
    </div>
  );
}
