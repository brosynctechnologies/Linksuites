"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import type { FinishPlayRoundRequest, HighScoresDto, PlayGame, PlayResultDto, PlayRoundDto } from "@/lib/types/academic";
import { Badge, Button, Input, PageLoader, cx } from "@/components/ui";

/** How a game talks to the API: the student portal and the class device each pass their own. */
export interface PlayClient {
  start(game: PlayGame): Promise<PlayRoundDto>;
  finish(id: string, body: FinishPlayRoundRequest): Promise<PlayResultDto>;
  highScores(game: PlayGame): Promise<HighScoresDto>;
}

export const GAMES: { game: PlayGame; name: string; emoji: string; blurb: string }[] = [
  { game: "SpellingBee", name: "Spelling bee", emoji: "🐝", blurb: "Hear a word and spell it." },
  { game: "TimesTables", name: "Times-tables race", emoji: "✖️", blurb: "As many sums as you can in a minute." },
  { game: "Matching", name: "Matching game", emoji: "🃏", blurb: "Turn over two cards to find each pair." },
];

/** One game: deals a round, plays it, and shows the score (and the class's high scores when the school has them on). */
export function GameView({ game, client, onError }: { game: PlayGame; client: PlayClient; onError: (err: unknown) => void }) {
  const [round, setRound] = useState<PlayRoundDto | null>(null);
  const [result, setResult] = useState<PlayResultDto | null>(null);
  const [busy, setBusy] = useState(false);
  const [nonce, setNonce] = useState(0);

  useEffect(() => {
    let live = true;
    client
      .start(game)
      .then((r) => {
        if (live) setRound(r);
      })
      .catch((err) => live && onError(err));
    return () => {
      live = false;
    };
  }, [client, game, nonce, onError]);

  async function finish(body: FinishPlayRoundRequest) {
    if (!round || busy) return;
    setBusy(true);
    try {
      setResult(await client.finish(round.id, body));
    } catch (err) {
      onError(err);
    } finally {
      setBusy(false);
    }
  }

  function again() {
    setRound(null);
    setResult(null);
    setNonce((n) => n + 1);
  }

  if (result) return <Result result={result} client={client} onAgain={again} />;
  if (!round) return <PageLoader label="Getting the game ready…" />;
  if (round.game === "SpellingBee") return <SpellingBee key={round.id} round={round} busy={busy} onFinish={finish} />;
  if (round.game === "TimesTables") return <TimesRace key={round.id} round={round} busy={busy} onFinish={finish} />;
  return <Matching key={round.id} round={round} busy={busy} onFinish={finish} />;
}

function say(word: string) {
  try {
    const speech = window.speechSynthesis;
    if (!speech) return;
    speech.cancel();
    const u = new SpeechSynthesisUtterance(word.toLowerCase());
    u.rate = 0.8;
    speech.speak(u);
  } catch {
    // No speech on this device: the hint still shows.
  }
}

function SpellingBee({ round, busy, onFinish }: { round: PlayRoundDto; busy: boolean; onFinish: (body: FinishPlayRoundRequest) => void }) {
  const [index, setIndex] = useState(0);
  const [answers, setAnswers] = useState<string[]>([]);
  const [draft, setDraft] = useState("");
  const word = round.words[index];

  useEffect(() => {
    if (word) say(word);
  }, [word]);

  function next(e: FormEvent) {
    e.preventDefault();
    const all = [...answers, draft.trim()];
    setAnswers(all);
    setDraft("");
    if (all.length >= round.words.length) onFinish({ answers: all });
    else setIndex(index + 1);
  }

  if (round.words.length === 0) return <p className="text-sm text-muted">There are no words to spell yet.</p>;
  return (
    <form className="min-w-0 space-y-3" onSubmit={next}>
      <p className="tnum text-sm text-muted">
        Word {Math.min(index + 1, round.words.length)} of {round.words.length}
      </p>
      <Button variant="secondary" onClick={() => say(word)}>
        🔊 Hear the word
      </Button>
      <p className="slab text-2xl font-bold tracking-[0.3em] text-ink" aria-label={`Starts with ${word[0]}, ${word.length} letters`}>
        {word[0]}
        {"_".repeat(word.length - 1)}
      </p>
      <Input label="Spell it" autoComplete="off" autoCapitalize="characters" spellCheck={false} value={draft} onChange={(e) => setDraft(e.target.value)} maxLength={20} />
      <Button type="submit" loading={busy}>
        {index + 1 >= round.words.length ? "Finish" : "Next word"}
      </Button>
    </form>
  );
}

function TimesRace({ round, busy, onFinish }: { round: PlayRoundDto; busy: boolean; onFinish: (body: FinishPlayRoundRequest) => void }) {
  const [started] = useState(() => Date.now());
  const [now, setNow] = useState(() => Date.now());
  const [index, setIndex] = useState(0);
  const [answers, setAnswers] = useState<string[]>([]);
  const [draft, setDraft] = useState("");
  const sent = useRef(false);
  const left = Math.max(0, round.seconds - Math.floor((now - started) / 1000));

  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), 250);
    return () => window.clearInterval(t);
  }, []);

  useEffect(() => {
    if (left > 0 || sent.current) return;
    sent.current = true;
    onFinish({ answers });
  }, [left, answers, onFinish]);

  function next(e: FormEvent) {
    e.preventDefault();
    if (sent.current) return;
    const all = [...answers, draft.trim()];
    setAnswers(all);
    setDraft("");
    if (all.length >= round.questions.length) {
      sent.current = true;
      onFinish({ answers: all });
    } else setIndex(index + 1);
  }

  const q = round.questions[Math.min(index, round.questions.length - 1)];
  return (
    <form className="min-w-0 space-y-3" onSubmit={next}>
      <div className="flex justify-between gap-2 text-sm text-muted">
        <span className="tnum">
          Sum {Math.min(index + 1, round.questions.length)} of {round.questions.length}
        </span>
        <span className={cx("tnum font-bold", left <= 10 ? "text-brick" : "text-ink")} role="timer">
          {left}s
        </span>
      </div>
      <p className="slab tnum text-4xl font-bold text-ink">
        {q.a} × {q.b} = ?
      </p>
      <Input label="Answer" type="number" inputMode="numeric" autoComplete="off" value={draft} onChange={(e) => setDraft(e.target.value)} disabled={left === 0} />
      <Button type="submit" loading={busy} disabled={left === 0}>
        Next
      </Button>
    </form>
  );
}

function Matching({ round, busy, onFinish }: { round: PlayRoundDto; busy: boolean; onFinish: (body: FinishPlayRoundRequest) => void }) {
  const [matched, setMatched] = useState<Set<number>>(new Set());
  const [open, setOpen] = useState<number[]>([]);
  const [turns, setTurns] = useState<[number, number][]>([]);
  const done = matched.size === round.cards.length && round.cards.length > 0;

  function tap(i: number) {
    if (busy || done || matched.has(i) || open.includes(i) || open.length === 2) return;
    const next = [...open, i];
    setOpen(next);
    if (next.length < 2) return;
    const turn: [number, number] = [next[0], next[1]];
    const all = [...turns, turn];
    setTurns(all);
    if (round.cards[turn[0]] === round.cards[turn[1]]) {
      const now = new Set(matched).add(turn[0]).add(turn[1]);
      setMatched(now);
      setOpen([]);
      if (now.size === round.cards.length) onFinish({ pairs: all });
    } else {
      window.setTimeout(() => setOpen([]), 800);
    }
  }

  return (
    <div className="min-w-0 space-y-3">
      <p className="tnum text-sm text-muted">
        {matched.size / 2} of {round.cards.length / 2} pairs · {turns.length} turns
      </p>
      <div className="grid max-w-lg grid-cols-3 gap-2 sm:grid-cols-4" role="group" aria-label="Cards">
        {round.cards.map((card, i) => {
          const shown = matched.has(i) || open.includes(i);
          return (
            <button
              key={i}
              type="button"
              aria-label={shown ? card : `Card ${i + 1}, face down`}
              onClick={() => tap(i)}
              className={cx(
                "slab flex aspect-[4/3] min-w-0 items-center justify-center rounded-control border p-1 text-sm font-bold break-all",
                matched.has(i) ? "border-pass bg-pass-wash text-pass" : shown ? "border-blazer bg-blazer-wash text-ink" : "border-rule bg-blazer text-white",
              )}
            >
              {shown ? card : "?"}
            </button>
          );
        })}
      </div>
    </div>
  );
}

function Result({ result, client, onAgain }: { result: PlayResultDto; client: PlayClient; onAgain: () => void }) {
  const [board, setBoard] = useState<HighScoresDto | null>(null);
  useEffect(() => {
    if (!result.highScoresEnabled) return;
    let live = true;
    client
      .highScores(result.game)
      .then((b) => {
        if (live) setBoard(b);
      })
      .catch(() => undefined);
    return () => {
      live = false;
    };
  }, [client, result]);

  return (
    <div className="min-w-0 space-y-3">
      <p className="slab tnum text-3xl font-bold text-ink">
        {result.score} <span className="text-lg font-semibold text-muted">of {result.maxScore}</span>
      </p>
      {result.late && <p className="text-sm text-muted">Time ran out before the answers arrived, so this round doesn&apos;t score.</p>}
      <p className="tnum text-sm text-slate-700">Your best: {result.best}</p>
      {board && board.enabled && board.entries.length > 0 && (
        <div className="min-w-0 space-y-1">
          <p className="text-sm font-bold text-ink">Class high scores</p>
          <ol className="max-w-xs space-y-0.5 text-sm text-slate-800">
            {board.entries.map((e) => (
              <li key={e.rank} className="tnum flex justify-between gap-2">
                <span className="min-w-0 truncate">
                  {e.rank}. {e.firstName}
                </span>
                <Badge tone={e.rank === 1 ? "pass" : "neutral"}>{e.score}</Badge>
              </li>
            ))}
          </ol>
        </div>
      )}
      <Button onClick={onAgain}>Play again</Button>
    </div>
  );
}
