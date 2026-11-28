"use client";

import { useCallback, useState } from "react";
import { api, toApiError, type ApiError } from "@/lib/api";
import { useApi } from "@/lib/use-api";
import type { HighScoresDto, PlayGame, PlayResultDto, PlayRoundDto, PlayTeaserDto, WordSearchDto } from "@/lib/types/academic";
import { ApiErrorView, Button, EmptyState, Notice, PageHeader, PageLoader, SectionTitle, cx, panelClass } from "@/components/ui";
import { WordSearch } from "@/components/play/word-search";
import { GAMES, GameView, type PlayClient } from "@/components/play/games";

const PLAY_OFF = "Play is turned off for this school.";

function isPlayOff(error: ApiError | undefined): boolean {
  return !!error && error.status === 404 && (error.code === "play_off" || error.detail === PLAY_OFF);
}

const studentClient: PlayClient = {
  start: (game) => api<PlayRoundDto>("/api/student/play/rounds", { method: "POST", body: { game } }),
  finish: (id, body) => api<PlayResultDto>(`/api/student/play/rounds/${id}/finish`, { method: "POST", body }),
  highScores: (game) => api<HighScoresDto>(`/api/student/play/high-scores?game=${game}`),
};

/** The scored games: the spelling bee, the times-tables race and the matching game. */
function StudentGames() {
  const [game, setGame] = useState<PlayGame | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const onError = useCallback((err: unknown) => setError(toApiError(err)), []);
  const chosen = GAMES.find((g) => g.game === game);

  return (
    <section className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")} aria-labelledby="games">
      <SectionTitle
        id="games"
        action={
          chosen && (
            <Button
              variant="secondary"
              onClick={() => {
                setGame(null);
                setError(null);
              }}
            >
              All games
            </Button>
          )
        }
      >
        {chosen ? chosen.name : "Games"}
      </SectionTitle>
      {error && <ApiErrorView error={error} />}
      {!chosen ? (
        <ul className="grid w-full min-w-0 gap-2 sm:grid-cols-3" aria-label="Games">
          {GAMES.map((g) => (
            <li key={g.game}>
              <button
                type="button"
                onClick={() => {
                  setError(null);
                  setGame(g.game);
                }}
                className="flex w-full min-w-0 items-center gap-3 rounded-control border border-rule bg-surface p-3 text-left hover:bg-slate-50"
              >
                <span aria-hidden className="text-3xl">
                  {g.emoji}
                </span>
                <span className="min-w-0">
                  <span className="block font-bold text-ink">{g.name}</span>
                  <span className="block text-xs text-muted">{g.blurb}</span>
                </span>
              </button>
            </li>
          ))}
        </ul>
      ) : (
        !error && <GameView game={chosen.game} client={studentClient} onError={onError} />
      )}
    </section>
  );
}

export default function StudentPlayPage() {
  const puzzle = useApi<WordSearchDto>("/api/student/play/word-search");
  const teasers = useApi<PlayTeaserDto[]>("/api/student/play/teasers");
  const off = isPlayOff(puzzle.error) || isPlayOff(teasers.error);

  return (
    <div className="min-w-0 space-y-5">
      <PageHeader title="Play" subtitle="Games, a word search and a few brain teasers. Nothing here counts towards your scores." />
      {off ? (
        <Notice>{PLAY_OFF} Ask your teacher if you think it should be on.</Notice>
      ) : (
        <>
          <StudentGames />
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
