"use client";

import { useCallback, useEffect, useState, type FormEvent } from "react";
import { toApiError, type ApiError } from "@/lib/api";
import { CODE_LENGTH, PICTURES } from "@/lib/pictures";
import type { HighScoresDto, PlayGame, PlayResultDto, PlayRoundDto, WordSearchDto } from "@/lib/types/academic";
import { GAMES, GameView, type PlayClient } from "@/components/play/games";
import type { ClassDeviceRegisteredDto, ClassDeviceViewDto, DevicePupilDto, PupilMeDto, PupilSignedInDto } from "@/lib/types/devices";
import { ApiErrorView, Button, ErrorBox, Input, Notice, PageLoader, cx, panelClass } from "@/components/ui";
import { WordSearch } from "@/components/play/word-search";
import { deviceCall, deviceToken, isDeviceGone, pupilToken, setDeviceToken, setPupilToken } from "./device-api";

type Stage = "loading" | "setup" | "class" | "pupil";

/**
 * The school's own tablet for one class (nursery logins). A teacher sets it up once with the class teacher's short-lived code; then
 * pupils tap their name and their four pictures, and play. Nothing else in SchoolLink opens here.
 */
export default function ClassDevicePage() {
  const [stage, setStage] = useState<Stage>("loading");

  useEffect(() => {
    // Storage is read after the first paint: the server never sees it.
    const next: Stage = !deviceToken() ? "setup" : pupilToken() ? "pupil" : "class";
    const t = window.setTimeout(() => setStage(next), 0);
    return () => window.clearTimeout(t);
  }, []);

  const deviceGone = useCallback(() => {
    setDeviceToken(null);
    setPupilToken(null);
    setStage("setup");
  }, []);
  const signedOut = useCallback(() => {
    setPupilToken(null);
    setStage("class");
  }, []);

  return (
    <main className="mx-auto min-h-dvh w-full max-w-3xl min-w-0 space-y-4 px-4 py-6">
      {stage === "loading" && <PageLoader />}
      {stage === "setup" && <Setup onDone={() => setStage("class")} />}
      {stage === "class" && <ClassGrid onSignedIn={() => setStage("pupil")} onDeviceGone={deviceGone} />}
      {stage === "pupil" && <PupilHome onSignedOut={signedOut} onDeviceGone={deviceGone} />}
    </main>
  );
}

function Setup({ onDone }: { onDone: () => void }) {
  const [code, setCode] = useState("");
  const [label, setLabel] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      const res = await deviceCall<ClassDeviceRegisteredDto>("/api/class-device/register", { method: "POST", body: { code, label: label.trim() || null } });
      setDeviceToken(res.deviceToken);
      onDone();
    } catch (err) {
      setError(toApiError(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")} onSubmit={submit}>
      <h1 className="slab text-xl font-bold text-ink">Set up this tablet for a class</h1>
      <p className="text-sm text-slate-700">
        For teachers. On SchoolLink, open Class devices, choose the class and press Set up a tablet. Enter the code it shows here. The tablet then works for that class only.
      </p>
      <ErrorBox error={error} />
      <Input label="Setup code" required autoComplete="off" autoCapitalize="characters" maxLength={12} value={code} onChange={(e) => setCode(e.target.value)} />
      <Input label="Name for this tablet (optional)" maxLength={60} value={label} onChange={(e) => setLabel(e.target.value)} hint="For example: Blue tablet." />
      <Button type="submit" loading={busy}>
        Set up
      </Button>
    </form>
  );
}

function ClassGrid({ onSignedIn, onDeviceGone }: { onSignedIn: () => void; onDeviceGone: () => void }) {
  const [view, setView] = useState<ClassDeviceViewDto | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [pupil, setPupil] = useState<DevicePupilDto | null>(null);

  const load = useCallback(async () => {
    setError(null);
    try {
      setView(await deviceCall<ClassDeviceViewDto>("/api/class-device"));
    } catch (err) {
      if (isDeviceGone(err)) onDeviceGone();
      else setError(toApiError(err));
    }
  }, [onDeviceGone]);

  useEffect(() => {
    const t = window.setTimeout(() => void load(), 0);
    return () => window.clearTimeout(t);
  }, [load]);

  if (error) return <ApiErrorView error={error} onRetry={load} />;
  if (!view) return <PageLoader />;
  if (pupil) return <CodePad pupil={pupil} onBack={() => setPupil(null)} onSignedIn={onSignedIn} onDeviceGone={onDeviceGone} />;

  return (
    <div className="min-w-0 space-y-4">
      <header className="min-w-0">
        <p className="text-sm text-muted">{view.schoolName}</p>
        <h1 className="slab text-2xl font-bold text-ink">{view.className}: who are you?</h1>
      </header>
      {view.pupils.length === 0 ? (
        <Notice>No pupil has a picture code yet. The class teacher sets them on SchoolLink.</Notice>
      ) : (
        <ul className="grid grid-cols-2 gap-3 sm:grid-cols-3 md:grid-cols-4" aria-label="Pupils">
          {view.pupils.map((p) => (
            <li key={p.studentId}>
              <button
                type="button"
                onClick={() => setPupil(p)}
                className="flex w-full min-w-0 flex-col items-center gap-2 rounded-control border border-rule bg-surface p-3 hover:bg-slate-50"
              >
                <Avatar pupil={p} />
                <span className="w-full truncate text-center text-lg font-bold text-ink">{p.firstName}</span>
              </button>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function Avatar({ pupil }: { pupil: DevicePupilDto }) {
  if (pupil.photoUrl) {
    // A short-lived signed link to the pupil's own photo.
    return <img src={pupil.photoUrl} alt="" className="h-20 w-20 rounded-full object-cover" />;
  }
  return (
    <span aria-hidden className="slab flex h-20 w-20 items-center justify-center rounded-full bg-blazer-wash text-3xl font-bold text-blazer">
      {pupil.firstName.slice(0, 1)}
    </span>
  );
}

function CodePad({
  pupil,
  onBack,
  onSignedIn,
  onDeviceGone,
}: {
  pupil: DevicePupilDto;
  onBack: () => void;
  onSignedIn: () => void;
  onDeviceGone: () => void;
}) {
  const [code, setCode] = useState<number[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  async function tap(n: number) {
    if (busy || code.length >= CODE_LENGTH) return;
    const next = [...code, n];
    setCode(next);
    setError(null);
    if (next.length < CODE_LENGTH) return;
    setBusy(true);
    try {
      const res = await deviceCall<PupilSignedInDto>("/api/class-device/sign-in", { method: "POST", body: { studentId: pupil.studentId, code: next } });
      setPupilToken(res.pupilToken);
      onSignedIn();
    } catch (err) {
      if (isDeviceGone(err)) return onDeviceGone();
      setError(toApiError(err));
      setCode([]);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="min-w-0 space-y-4">
      <div className="flex min-w-0 items-center gap-3">
        <Avatar pupil={pupil} />
        <h1 className="slab text-2xl font-bold text-ink">Hello {pupil.firstName}! Tap your pictures.</h1>
      </div>
      <div className="flex gap-2" aria-label={`${code.length} of ${CODE_LENGTH} pictures`}>
        {Array.from({ length: CODE_LENGTH }, (_, i) => (
          <span key={i} className={cx("flex h-14 w-14 items-center justify-center rounded-control border-2 text-3xl", i < code.length ? "border-blazer bg-blazer-wash" : "border-rule bg-surface")}>
            {i < code.length ? "●" : ""}
          </span>
        ))}
      </div>
      {error && <Notice tone={error.code === "pupil_locked" ? "warning" : "error"}>{error.message}</Notice>}
      <div className="grid max-w-lg grid-cols-5 gap-2" role="group" aria-label="Pictures">
        {PICTURES.map((p, i) => (
          <button
            key={p.name}
            type="button"
            aria-label={p.name}
            disabled={busy}
            onClick={() => void tap(i)}
            className="flex aspect-square items-center justify-center rounded-control border border-rule bg-surface text-4xl hover:bg-slate-50 disabled:opacity-60"
          >
            {p.emoji}
          </button>
        ))}
      </div>
      <div className="flex flex-wrap gap-2">
        <Button variant="secondary" disabled={busy || code.length === 0} onClick={() => setCode((c) => c.slice(0, -1))}>
          Undo
        </Button>
        <Button variant="secondary" disabled={busy} onClick={onBack}>
          That&apos;s not me
        </Button>
      </div>
    </div>
  );
}

type Game = "word-search" | PlayGame;

const deviceClient: PlayClient = {
  start: (game) => deviceCall<PlayRoundDto>("/api/class-device/play/rounds", { method: "POST", body: { game }, pupil: true }),
  finish: (id, body) => deviceCall<PlayResultDto>(`/api/class-device/play/rounds/${id}/finish`, { method: "POST", body, pupil: true }),
  highScores: (game) => deviceCall<HighScoresDto>(`/api/class-device/play/high-scores?game=${game}`, { pupil: true }),
};

function PupilHome({ onSignedOut, onDeviceGone }: { onSignedOut: () => void; onDeviceGone: () => void }) {
  const [me, setMe] = useState<PupilMeDto | null>(null);
  const [error, setError] = useState<ApiError | null>(null);
  const [game, setGame] = useState<Game | null>(null);

  /** A 401 on a pupil route: the device was ended (set it up again) or the pupil's time is up (back to the names). */
  const gone = useCallback(
    (err: unknown) => {
      if (isDeviceGone(err)) onDeviceGone();
      else if (toApiError(err).status === 401) onSignedOut();
      else setError(toApiError(err));
    },
    [onDeviceGone, onSignedOut],
  );

  useEffect(() => {
    let live = true;
    void deviceCall<PupilMeDto>("/api/class-device/me", { pupil: true })
      .then((m) => live && setMe(m))
      .catch((err) => live && gone(err));
    return () => {
      live = false;
    };
  }, [gone]);

  async function signOut() {
    try {
      await deviceCall<void>("/api/class-device/sign-out", { method: "POST", pupil: true });
    } catch {
      // Signed out on this tablet either way.
    }
    onSignedOut();
  }

  if (error) return <ApiErrorView error={error} />;
  if (!me) return <PageLoader />;

  return (
    <div className="min-w-0 space-y-4">
      <div className="flex min-w-0 flex-wrap items-center justify-between gap-2">
        <h1 className="slab text-2xl font-bold text-ink">Hi {me.firstName}!</h1>
        <Button variant="secondary" onClick={signOut}>
          I&apos;m done
        </Button>
      </div>
      {!me.playEnabled ? (
        <Notice>Play is turned off for your school.</Notice>
      ) : game === null ? (
        <ul className="grid grid-cols-2 gap-3" aria-label="Games">
          {GAMES.map((g) => (
            <GameButton key={g.game} label={g.name} emoji={g.emoji} onClick={() => setGame(g.game)} />
          ))}
          <GameButton label="Word search" emoji="🔎" onClick={() => setGame("word-search")} />
        </ul>
      ) : (
        <section className={cx(panelClass, "w-full min-w-0 space-y-3 p-4")}>
          <Button variant="secondary" onClick={() => setGame(null)}>
            Back to games
          </Button>
          {game === "word-search" ? <DeviceWordSearch onError={gone} /> : <GameView game={game} client={deviceClient} onError={gone} />}
        </section>
      )}
    </div>
  );
}

function GameButton({ label, emoji, onClick }: { label: string; emoji: string; onClick: () => void }) {
  return (
    <li>
      <button type="button" onClick={onClick} className="flex w-full flex-col items-center gap-2 rounded-control border border-rule bg-surface p-4 hover:bg-slate-50">
        <span aria-hidden className="text-5xl">
          {emoji}
        </span>
        <span className="text-lg font-bold text-ink">{label}</span>
      </button>
    </li>
  );
}

function DeviceWordSearch({ onError }: { onError: (err: unknown) => void }) {
  const [puzzle, setPuzzle] = useState<WordSearchDto | null>(null);
  const load = useCallback(async () => {
    setPuzzle(null);
    try {
      setPuzzle(await deviceCall<WordSearchDto>("/api/class-device/play/word-search", { pupil: true }));
    } catch (err) {
      onError(err);
    }
  }, [onError]);
  useEffect(() => {
    const t = window.setTimeout(() => void load(), 0);
    return () => window.clearTimeout(t);
  }, [load]);
  if (!puzzle) return <PageLoader label="Making a puzzle…" />;
  return (
    <div className="min-w-0 space-y-3">
      <WordSearch key={puzzle.grid.map((row) => row.join("")).join("|")} puzzle={puzzle} />
      <Button variant="secondary" onClick={() => void load()}>
        New puzzle
      </Button>
    </div>
  );
}
