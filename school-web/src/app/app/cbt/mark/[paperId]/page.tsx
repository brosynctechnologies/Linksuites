"use client";

import { useParams } from "next/navigation";
import { useEffect, useState, type FormEvent, type KeyboardEvent } from "react";
import { api } from "@/lib/api";
import { useAction } from "@/lib/mutate";
import { useRole } from "@/lib/roles";
import { useApi } from "@/lib/use-api";
import type { CbtTheoryAnswerDto, CbtTheoryDto, CbtTheoryMarkedDto, MarkTheoryAnswerRequest } from "@/lib/types/academic";
import { ApiErrorView, Badge, Button, EmptyState, ErrorBox, Input, Notice, PageHeader, PageLoader, Select, Textarea, cx, panelClass } from "@/components/ui";
import { AcademicNoAccess, score, useReadOnly } from "../../../scores/academic-shared";

const MAX_COMMENT = 1000;

/**
 * Marking written (theory) answers: one question at a time, one student's answer at a time. Enter in the marks box (or Ctrl+Enter in
 * the comment) saves and moves to the next answer; the last mark of a sitting finishes its total, and a counted test writes the score.
 */
export default function MarkTheoryPage() {
  const { paperId } = useParams<{ paperId: string }>();
  const role = useRole();
  const readOnly = useReadOnly();
  const view = useApi<CbtTheoryDto>(role === "Accountant" ? null : `/api/school/cbt/papers/${paperId}/theory`);
  const [questionPick, setQuestionPick] = useState<string | null>(null);

  if (role === "Accountant") return <AcademicNoAccess what="Marking" />;

  const data = view.data;
  const questions = data?.questions ?? [];
  const question = questions.find((q) => q.questionId === questionPick) ?? questions.find((q) => q.marked < q.answers.length) ?? questions[0];

  return (
    <div className="min-w-0 space-y-4">
      <PageHeader title={data ? `Mark: ${data.title}` : "Mark written answers"} back="/app/cbt" subtitle="One answer at a time. Enter saves the mark and opens the next answer." />
      {view.error && <ApiErrorView error={view.error} onRetry={view.reload} />}
      {!data && !view.error && <PageLoader label="Opening the answers…" />}
      {data && questions.length === 0 && <EmptyState title="No written questions" text="This test has only questions with options, which are marked automatically." />}
      {data && questions.length > 0 && (
        <>
          <Notice tone={data.pending > 0 ? "info" : "success"}>
            {data.pending > 0
              ? `${data.pending} written ${data.pending === 1 ? "answer is" : "answers are"} still to mark.${data.counted ? " A student's score goes on the score sheet once all their written answers are marked." : ""}`
              : "Every written answer handed in so far is marked."}
          </Notice>
          <div className="w-full min-w-0 sm:w-96">
            <Select label="Question" value={question?.questionId ?? ""} onChange={(e) => setQuestionPick(e.target.value)}>
              {questions.map((q, i) => (
                <option key={q.questionId} value={q.questionId}>
                  {i + 1}. {q.stem.length > 60 ? `${q.stem.slice(0, 57)}…` : q.stem} ({q.marked}/{q.answers.length} marked)
                </option>
              ))}
            </Select>
          </div>
          {question && (
            <QuestionMarker
              key={question.questionId}
              stem={question.stem}
              marks={question.marks}
              guide={question.guide}
              answers={question.answers}
              readOnly={readOnly}
              onMarked={(answer) =>
                view.setData({
                  ...data,
                  pending: data.pending - (question.answers.find((a) => a.itemId === answer.itemId)?.marksAwarded === null ? 1 : 0),
                  questions: data.questions.map((q) =>
                    q.questionId !== question.questionId
                      ? q
                      : {
                          ...q,
                          marked: q.answers.filter((a) => (a.itemId === answer.itemId ? answer.marksAwarded : a.marksAwarded) !== null).length,
                          answers: q.answers.map((a) => (a.itemId === answer.itemId ? answer : a)),
                        },
                  ),
                })
              }
            />
          )}
        </>
      )}
    </div>
  );
}

function QuestionMarker({
  stem,
  marks,
  guide,
  answers,
  readOnly,
  onMarked,
}: {
  stem: string;
  marks: number;
  guide: string | null;
  answers: CbtTheoryAnswerDto[];
  readOnly: boolean;
  onMarked: (answer: CbtTheoryAnswerDto) => void;
}) {
  const firstUnmarked = answers.findIndex((a) => a.marksAwarded === null);
  const [index, setIndex] = useState(firstUnmarked >= 0 ? firstUnmarked : 0);
  const answer = answers[Math.min(index, answers.length - 1)];

  return (
    <div className="min-w-0 space-y-3">
      <section className={cx(panelClass, "w-full min-w-0 space-y-2 p-4")}>
        <p className="text-sm font-bold break-words whitespace-pre-line text-ink">{stem}</p>
        <p className="tnum text-xs text-muted">Out of {score(marks)}</p>
        {guide && <p className="text-sm break-words whitespace-pre-line text-slate-700">Marking guide: {guide}</p>}
      </section>
      {answers.length === 0 && <EmptyState title="No answers yet" text="Answers show here once students hand the test in." />}
      {answer && (
        <AnswerCard
          key={answer.itemId}
          answer={answer}
          position={index + 1}
          count={answers.length}
          marks={marks}
          readOnly={readOnly}
          onPrevious={index > 0 ? () => setIndex(index - 1) : undefined}
          onNext={index < answers.length - 1 ? () => setIndex(index + 1) : undefined}
          onSaved={(saved) => {
            onMarked(saved);
            // Move on to the next answer still to mark, else the next one.
            const after = answers.findIndex((a, i) => i > index && a.marksAwarded === null && a.itemId !== saved.itemId);
            if (after >= 0) setIndex(after);
            else if (index < answers.length - 1) setIndex(index + 1);
          }}
        />
      )}
    </div>
  );
}

function AnswerCard({
  answer,
  position,
  count,
  marks,
  readOnly,
  onPrevious,
  onNext,
  onSaved,
}: {
  answer: CbtTheoryAnswerDto;
  position: number;
  count: number;
  marks: number;
  readOnly: boolean;
  onPrevious?: () => void;
  onNext?: () => void;
  onSaved: (answer: CbtTheoryAnswerDto) => void;
}) {
  const [value, setValue] = useState(answer.marksAwarded === null ? "" : String(answer.marksAwarded));
  const [comment, setComment] = useState(answer.comment ?? "");
  const [done, setDone] = useState<CbtTheoryMarkedDto | null>(null);
  const save = useAction();


  useEffect(() => {
    document.getElementById(`marks-${answer.itemId}`)?.focus();
  }, [answer.itemId]);

  async function submit(e?: FormEvent) {
    e?.preventDefault();
    if (readOnly || value.trim() === "") return;
    const body: MarkTheoryAnswerRequest = { marks: Number(value), comment: comment.trim() || null };
    const res = await save.run(() => api<CbtTheoryMarkedDto>(`/api/school/cbt/theory-answers/${answer.itemId}`, { method: "PUT", body }));
    if (res.ok) {
      setDone(res.data);
      onSaved(res.data.answer);
    }
  }

  function onCommentKey(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) {
      e.preventDefault();
      void submit();
    }
  }

  return (
    <form className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")} onSubmit={submit} aria-label={`Answer ${position} of ${count}`}>
      <div className="flex min-w-0 flex-wrap items-start justify-between gap-2">
        <span className="min-w-0">
          <span className="block text-sm font-bold break-words text-ink">{answer.name}</span>
          <span className="block text-xs text-muted">
            {answer.admissionNo} · Answer {position} of {count}
          </span>
        </span>
        <Badge tone={answer.marksAwarded === null ? "neutral" : "pass"}>
          {answer.marksAwarded === null ? "To mark" : `Marked ${score(answer.marksAwarded)}/${score(marks)}`}
        </Badge>
      </div>
      <p className="min-h-16 rounded-control border border-rule bg-surface px-3 py-2.5 text-sm break-words whitespace-pre-line text-ink">
        {answer.text ?? <span className="text-muted">No answer written.</span>}
      </p>
      <ErrorBox error={save.error} />
      {done && <p className="text-xs text-muted" role="status">Saved. Total for this sitting: {score(done.totalMarks)}{done.complete ? " (complete)" : ""}.</p>}
      {!readOnly && (
        <div className="grid w-full min-w-0 gap-3 sm:grid-cols-[10rem_1fr]">
          <Input
            id={`marks-${answer.itemId}`}
            label={`Marks (0 to ${score(marks)})`}
            type="number"
            inputMode="decimal"
            min="0"
            max={marks}
            step="0.1"
            required
            value={value}
            onChange={(e) => setValue(e.target.value)}
          />
          <Textarea
            label="Comment (optional)"
            maxLength={MAX_COMMENT}
            value={comment}
            onChange={(e) => setComment(e.target.value)}
            onKeyDown={onCommentKey}
            hint="The student sees it with the marks once the answers are released. Ctrl+Enter saves."
          />
        </div>
      )}
      <div className="flex flex-wrap gap-2">
        {!readOnly && (
          <Button type="submit" loading={save.busy}>
            Save and next
          </Button>
        )}
        <Button variant="secondary" onClick={onPrevious} disabled={!onPrevious}>
          Previous
        </Button>
        <Button variant="secondary" onClick={onNext} disabled={!onNext}>
          Skip
        </Button>
      </div>
    </form>
  );
}
