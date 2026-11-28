"use client";

import { useParams } from "next/navigation";
import { useCallback, useEffect, useRef, useState } from "react";
import { api, toApiError, type ApiError } from "@/lib/api";
import { formatStamp } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { useApi } from "@/lib/use-api";
import type {
  CbtAttemptOpenDto,
  CbtAttemptViewDto,
  CbtOpenItemDto,
  CbtStartDto,
  SaveCbtAnswerRequest,
  StudentCbtPaperDto,
} from "@/lib/types/academic";
import { ApiErrorView, Badge, Button, ErrorBox, Notice, PageHeader, PageLoader, cx, panelClass } from "@/components/ui";
import { score } from "../../../parent/_shared";
import { clock, isMarkedAttempt, isOpenAttempt, windowState } from "../cbt-shared";

const TIME_UP = "Time is up. Your answers were saved.";

export default function StudentCbtPage() {
  const { paperId } = useParams<{ paperId: string }>();
  const list = useApi<StudentCbtPaperDto[]>("/api/student/cbt/papers");
  const [started, setStarted] = useState<{ paperId: string; attemptId: string } | null>(null);
  const paper = list.data?.find((p) => p.id === paperId);
  const attemptId = (started?.paperId === paperId ? started.attemptId : null) ?? paper?.attemptId ?? null;

  return (
    <div className="min-w-0 space-y-4">
      <PageHeader
        title={paper?.title ?? "Test"}
        subtitle={paper ? `${paper.subject} · ${paper.durationMinutes} min${paper.counted ? "" : " · Practice"}` : undefined}
        back="/student/cbt"
      />
      {list.error && <ApiErrorView error={list.error} onRetry={list.reload} />}
      {!list.data && !list.error && <PageLoader />}
      {list.data && !paper && <ErrorBox error={TEST_MISSING} />}
      {paper && !attemptId && (
        <StartPanel
          paper={paper}
          onStarted={(s) => {
            setStarted({ paperId, attemptId: s.attemptId });
            list.reload();
          }}
        />
      )}
      {paper && attemptId && (
        <Attempt
          key={attemptId}
          attemptId={attemptId}
          onRestart={() => {
            setStarted(null);
            list.reload();
          }}
        />
      )}
    </div>
  );
}

const TEST_MISSING = "This test was not found.";
const REOPENED = "This sitting was reopened. Start the test again.";

function isReopened(error: ApiError | null | undefined): boolean {
  return !!error && error.status === 409 && (error.detail === REOPENED || error.message === REOPENED);
}

function StartPanel({ paper, onStarted }: { paper: StudentCbtPaperDto; onStarted: (started: CbtStartDto) => void }) {
  const start = useAction();
  const now = useNow();
  const state = windowState(paper, now);
  async function begin() {
    if (!window.confirm("Start the test now? The clock starts as soon as you begin, and you can only start once.")) return;
    const res = await start.run(() => api<CbtStartDto>(`/api/student/cbt/papers/${paper.id}/start`, { method: "POST" }));
    if (res.ok) onStarted(res.data);
  }
  return (
    <section className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")}>
      <p className="tnum text-sm text-slate-700">
        Opens {formatStamp(paper.openAt)}, closes {formatStamp(paper.closeAt)}
      </p>
      <p className="text-sm text-slate-800">
        Each question with options has one correct option, and your answer is saved as soon as you choose it. A written question has a box to type in; it saves as you type. When you finish, hand the test in to see your total. If time runs out first, it is handed in for you.
      </p>
      <p className="text-sm text-muted">The clock starts when you press Start, and the test ends when time runs out or the test closes.</p>
      <ApiErrorView error={start.error} />
      {state === "upcoming" && <Notice>This test isn&apos;t open yet. Come back when it opens.</Notice>}
      {state === "closed" && <Notice>This test has closed.</Notice>}
      {state === "open" && (
        <Button onClick={begin} loading={start.busy}>
          Start the test
        </Button>
      )}
    </section>
  );
}

function Attempt({ attemptId, onRestart }: { attemptId: string; onRestart: () => void }) {
  const view = useApi<CbtAttemptViewDto>(`/api/student/cbt/attempts/${attemptId}`);

  if (view.error) return <ApiErrorView error={view.error} onRetry={view.reload} />;
  if (!view.data) return <PageLoader label="Opening your test…" />;
  if (isOpenAttempt(view.data)) return <OpenAttempt attempt={view.data} onSubmitted={(next) => view.setData(next)} onRestart={onRestart} />;
  return <Result view={view.data} />;
}

function useNow(): number {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(t);
  }, []);
  return now;
}

function OpenAttempt({
  attempt,
  onSubmitted,
  onRestart,
}: {
  attempt: CbtAttemptOpenDto;
  onSubmitted: (view: CbtAttemptViewDto) => void;
  onRestart: () => void;
}) {
  const deviceNow = useNow();
  // The deadline is the server's: how far the device's clock is from the server's is measured once, when the sitting loads, so a
  // device clock that is fast or slow neither ends the test early nor lets it run past the deadline.
  const [skew] = useState(() => new Date(attempt.serverNow).getTime() - Date.now());
  const now = deviceNow + skew;
  const [items, setItems] = useState<CbtOpenItemDto[]>(attempt.items);
  const [saving, setSaving] = useState<Record<string, boolean>>({});
  const [saveError, setSaveError] = useState<ApiError | null>(null);
  const [timeUp, setTimeUp] = useState(false);
  const submit = useAction();

  const remaining = new Date(attempt.deadlineAt).getTime() - now;
  const over = timeUp || remaining <= 0;
  const answered = items.filter((i) => (i.kind === "Theory" ? !!i.text?.trim() : i.chosenIndex !== null)).length;

  function onWriteError(err: ApiError) {
    setSaveError(err);
    if (err.status === 400 && (err.detail === TIME_UP || err.message === TIME_UP)) setTimeUp(true);
  }

  // Written answers save a moment after typing stops; a hand-in saves what is still unsaved first.
  const flushers = useRef(new Map<string, () => Promise<void>>());
  const register = useCallback((itemId: string, flush: (() => Promise<void>) | null) => {
    if (flush) flushers.current.set(itemId, flush);
    else flushers.current.delete(itemId);
  }, []);
  async function flushWritten() {
    await Promise.all([...flushers.current.values()].map((f) => f()));
  }

  async function choose(item: CbtOpenItemDto, chosenIndex: number) {
    if (over || item.chosenIndex === chosenIndex) return;
    const previous = item.chosenIndex;
    setSaveError(null);
    setItems((current) => current.map((i) => (i.id === item.id ? { ...i, chosenIndex } : i)));
    setSaving((s) => ({ ...s, [item.id]: true }));
    try {
      const body: SaveCbtAnswerRequest = { itemId: item.id, chosenIndex };
      await api<CbtAttemptOpenDto>(`/api/student/cbt/attempts/${attempt.attemptId}/answers`, { method: "PUT", body });
    } catch (e) {
      const err = toApiError(e);
      setSaveError(err);
      if (err.status === 400 && (err.detail === TIME_UP || err.message === TIME_UP)) setTimeUp(true);
      setItems((current) => current.map((i) => (i.id === item.id ? { ...i, chosenIndex: previous } : i)));
    } finally {
      setSaving((s) => ({ ...s, [item.id]: false }));
    }
  }

  async function handIn() {
    const unanswered = items.length - answered;
    const prompt = unanswered > 0 ? `Hand in now? ${unanswered} question${unanswered === 1 ? " is" : "s are"} not answered.` : "Hand in your test now?";
    if (!window.confirm(prompt)) return;
    await flushWritten();
    const res = await submit.run(() => api<CbtAttemptViewDto>(`/api/student/cbt/attempts/${attempt.attemptId}/submit`, { method: "POST" }));
    if (res.ok) onSubmitted(res.data);
  }

  // When the clock reaches zero the test is handed in for the student. If that is refused (already handed in, or the term
  // was locked), reading the attempt again shows it marked, because the server marks a timed-out attempt when it is read.
  const autoHandedIn = useRef(false);
  useEffect(() => {
    if (!over || autoHandedIn.current) return;
    autoHandedIn.current = true;
    void (async () => {
      const res = await submit.run(() => api<CbtAttemptViewDto>(`/api/student/cbt/attempts/${attempt.attemptId}/submit`, { method: "POST" }));
      if (res.ok) {
        onSubmitted(res.data);
        return;
      }
      if (isReopened(res.error)) return;
      try {
        const latest = await api<CbtAttemptViewDto>(`/api/student/cbt/attempts/${attempt.attemptId}`);
        if (!isOpenAttempt(latest)) {
          submit.setError(null);
          onSubmitted(latest);
        }
      } catch {
        // The hand-in error stays on screen, with the button to try again.
      }
    })();
  }, [over, attempt.attemptId, submit, onSubmitted]);

  return (
    <div className="min-w-0 space-y-4">
      <div className={cx(panelClass, "sticky top-[calc(var(--support-bar,0px)+3.5rem)] z-20 flex w-full min-w-0 flex-wrap items-center justify-between gap-2 p-3 lg:top-[var(--support-bar,0px)]")}>
        <p className="text-sm text-slate-700" role="timer" aria-live="off">
          {over ? (
            <span className="font-bold text-brick">Time is up</span>
          ) : (
            <>
              Time left <span className="slab tnum text-lg font-bold text-ink">{clock(remaining)}</span>
            </>
          )}
        </p>
        <p className="tnum text-sm text-muted">
          {answered} of {items.length} answered
        </p>
      </div>
      {over && <Notice tone="warning">{TIME_UP}{submit.busy ? " Handing your test in…" : ""}</Notice>}
      <ErrorBox error={saveError} />
      <ol className="min-w-0 space-y-4" aria-label="Questions">
        {items.map((item, n) => (
          <li key={item.id} className={cx(panelClass, "w-full min-w-0 p-4")}>
            <fieldset className="min-w-0 space-y-2" disabled={over}>
              <legend className="mb-1 text-sm font-bold break-words whitespace-pre-line text-ink">
                {n + 1}. {item.stem}
                {item.kind === "Theory" && <span className="ml-1 font-normal text-muted">({score(item.marks)} marks)</span>}
              </legend>
              {item.kind === "Theory" && (
                <WrittenAnswer
                  attemptId={attempt.attemptId}
                  item={item}
                  disabled={over}
                  onSaved={(text) => setItems((current) => current.map((i) => (i.id === item.id ? { ...i, text } : i)))}
                  onError={onWriteError}
                  register={register}
                />
              )}
              {item.options.map((option, i) => (
                <label
                  key={i}
                  className={cx(
                    "flex min-h-11 w-full min-w-0 items-start gap-2.5 rounded-control border px-3 py-2.5 text-sm",
                    item.chosenIndex === i ? "border-blazer bg-blazer-wash text-ink" : "border-rule bg-surface text-slate-800",
                  )}
                >
                  <input
                    type="radio"
                    name={item.id}
                    className="mt-0.5 h-4 w-4 shrink-0 accent-[#6b1d33]"
                    checked={item.chosenIndex === i}
                    onChange={() => choose(item, i)}
                  />
                  <span className="min-w-0 break-words">{option}</span>
                </label>
              ))}
              {item.kind !== "Theory" && (
                <p className="h-4 text-xs text-muted" aria-live="polite">
                  {saving[item.id] ? "Saving…" : item.chosenIndex !== null ? "Saved" : ""}
                </p>
              )}
            </fieldset>
          </li>
        ))}
      </ol>
      <ApiErrorView error={submit.error} />
      {isReopened(saveError) || isReopened(submit.error) ? (
        <Button onClick={onRestart}>Start again</Button>
      ) : (
        <Button onClick={handIn} loading={submit.busy}>
          Hand in
        </Button>
      )}
    </div>
  );
}

const MAX_ANSWER = 5000;

/**
 * A written (theory) answer. It saves itself a moment after the student stops typing and when they leave the box, like a chosen
 * option; the server's deadline still decides when answers stop being taken.
 */
function WrittenAnswer({
  attemptId,
  item,
  disabled,
  onSaved,
  onError,
  register,
}: {
  attemptId: string;
  item: CbtOpenItemDto;
  disabled: boolean;
  onSaved: (text: string | null) => void;
  onError: (error: ApiError) => void;
  register: (itemId: string, flush: (() => Promise<void>) | null) => void;
}) {
  const [draft, setDraft] = useState(item.text ?? "");
  const [state, setState] = useState<"idle" | "saving" | "saved" | "failed">(item.text ? "saved" : "idle");
  const saved = useRef(item.text ?? "");
  const timer = useRef<number | null>(null);

  async function save(text: string) {
    if (timer.current !== null) {
      window.clearTimeout(timer.current);
      timer.current = null;
    }
    if (text === saved.current) return;
    setState("saving");
    try {
      const body: SaveCbtAnswerRequest = { itemId: item.id, text };
      await api<CbtAttemptOpenDto>(`/api/student/cbt/attempts/${attemptId}/answers`, { method: "PUT", body });
      saved.current = text;
      setState("saved");
      onSaved(text.trim() ? text : null);
    } catch (e) {
      setState("failed");
      onError(toApiError(e));
    }
  }

  // Hand-in waits for this box's unsaved text first.
  const latest = useRef(draft);
  const saveRef = useRef(save);
  useEffect(() => {
    latest.current = draft;
    saveRef.current = save;
  });
  useEffect(() => {
    register(item.id, () => saveRef.current(latest.current));
    return () => {
      register(item.id, null);
      if (timer.current !== null) window.clearTimeout(timer.current);
    };
  }, [item.id, register]);

  return (
    <div className="min-w-0 space-y-1">
      <label className="sr-only" htmlFor={`answer-${item.id}`}>
        Your answer
      </label>
      <textarea
        id={`answer-${item.id}`}
        className="min-h-40 w-full min-w-0 rounded-control border border-rule bg-surface px-3 py-2.5 text-sm text-ink"
        value={draft}
        maxLength={MAX_ANSWER}
        disabled={disabled}
        onChange={(e) => {
          const text = e.target.value;
          setDraft(text);
          setState("idle");
          if (timer.current !== null) window.clearTimeout(timer.current);
          timer.current = window.setTimeout(() => void save(text), 1500);
        }}
        onBlur={() => void save(draft)}
      />
      <p className="flex justify-between gap-2 text-xs text-muted" aria-live="polite">
        <span>{state === "saving" ? "Saving…" : state === "saved" ? "Saved" : state === "failed" ? "Not saved" : ""}</span>
        <span className="tnum">
          {draft.length.toLocaleString()} / {MAX_ANSWER.toLocaleString()}
        </span>
      </p>
    </div>
  );
}

function Result({ view }: { view: CbtAttemptViewDto }) {
  const marked = isMarkedAttempt(view) ? view : null;
  const submittedAt = "submittedAt" in view ? view.submittedAt : null;
  return (
    <div className="min-w-0 space-y-4">
      <section className={cx(panelClass, "w-full min-w-0 space-y-1 p-4")}>
        <p className="text-sm text-muted">Your total</p>
        <p className="slab tnum text-3xl font-bold text-ink">{"totalMarks" in view ? score(view.totalMarks) : ""}
          {"outOf" in view && <span className="text-lg font-semibold text-muted"> of {score(view.outOf)}</span>}
        </p>
        {submittedAt && <p className="text-xs text-muted">Handed in {formatStamp(submittedAt)}</p>}
        {"awaitingMarking" in view && view.awaitingMarking && (
          <Notice>Your teacher is still marking your written answers, so this total will go up.</Notice>
        )}
        {!marked && <p className="text-sm text-slate-700">Your teacher will show which answers were right after the test closes.</p>}
      </section>
      {marked && (
        <ol className="min-w-0 space-y-3" aria-label="Your answers">
          {marked.items.map((item, n) => (
            <li key={item.id} className={cx(panelClass, "w-full min-w-0 space-y-2 p-4")}>
              <div className="flex min-w-0 flex-wrap items-start justify-between gap-2">
                <p className="min-w-0 text-sm font-bold break-words whitespace-pre-line text-ink">
                  {n + 1}. {item.stem}
                </p>
                {item.kind === "Theory" ? (
                  <Badge tone={item.pending ? "neutral" : "pass"}>{item.pending ? "Being marked" : "Marked"}</Badge>
                ) : (
                  <Badge tone={item.correct ? "pass" : "brick"}>{item.correct ? "Right" : "Not right"}</Badge>
                )}
              </div>
              {item.kind === "Theory" ? (
                <>
                  <p className="text-sm break-words whitespace-pre-line text-slate-700">{item.text ?? "Not answered"}</p>
                  {item.comment && <p className="text-sm break-words whitespace-pre-line text-ink">Teacher: {item.comment}</p>}
                  <p className="tnum text-xs text-muted">
                    {item.pending ? `Out of ${score(item.marks)}` : `Marks ${score(item.marksAwarded)} of ${score(item.marks)}`}
                  </p>
                </>
              ) : (
                <>
                  <p className="text-sm break-words text-slate-700">
                    Your answer: {item.chosenIndex !== null ? item.options[item.chosenIndex] : "Not answered"}
                  </p>
                  <p className="tnum text-xs text-muted">Marks {score(item.marksAwarded)}</p>
                </>
              )}
            </li>
          ))}
        </ol>
      )}
    </div>
  );
}
