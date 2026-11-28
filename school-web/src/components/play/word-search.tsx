"use client";

import { useState } from "react";
import type { WordSearchDto } from "@/lib/types/academic";
import { Badge, cx } from "@/components/ui";

type Cell = { row: number; col: number };

/** Cells from `a` to `b` along one row (left to right) or one column (top to bottom). Null when they are not in a line. */
function cellsBetween(a: Cell, b: Cell): Cell[] | null {
  if (a.row === b.row) {
    const [from, to] = a.col <= b.col ? [a.col, b.col] : [b.col, a.col];
    return Array.from({ length: to - from + 1 }, (_, i) => ({ row: a.row, col: from + i }));
  }
  if (a.col === b.col) {
    const [from, to] = a.row <= b.row ? [a.row, b.row] : [b.row, a.row];
    return Array.from({ length: to - from + 1 }, (_, i) => ({ row: from + i, col: a.col }));
  }
  return null;
}

const key = (c: Cell) => `${c.row}:${c.col}`;

export function WordSearch({ puzzle }: { puzzle: WordSearchDto }) {
  const size = puzzle.grid.length;
  const [start, setStart] = useState<Cell | null>(null);
  const [found, setFound] = useState<Record<string, string[]>>({});
  const [miss, setMiss] = useState(false);
  const foundCells = new Set(Object.values(found).flat());
  const done = puzzle.words.length > 0 && puzzle.words.every((w) => found[w]);

  function tap(cell: Cell) {
    setMiss(false);
    if (!start) {
      setStart(cell);
      return;
    }
    const line = cellsBetween(start, cell);
    setStart(null);
    if (!line || line.length < 2) return;
    const text = line.map((c) => puzzle.grid[c.row][c.col]).join("");
    const word = puzzle.words.find((w) => w === text && !found[w]);
    if (word) setFound((current) => ({ ...current, [word]: line.map(key) }));
    else setMiss(true);
  }

  return (
    <div className="min-w-0 space-y-3">
      <p className="text-sm text-muted">Tap the first letter of a word, then its last letter. Words read left to right or top to bottom.</p>
      <div className="w-full min-w-0 overflow-auto rounded-control border border-rule">
        <div
          role="group"
          aria-label="Word search letters"
          className="grid w-full max-w-xl"
          style={{ gridTemplateColumns: `repeat(${size}, minmax(1.75rem, 1fr))` }}
        >
          {puzzle.grid.map((row, r) =>
            row.map((letter, c) => {
              const cell = { row: r, col: c };
              const isStart = start?.row === r && start?.col === c;
              const isFound = foundCells.has(key(cell));
              return (
                <button
                  key={key(cell)}
                  type="button"
                  aria-label={`${letter}, row ${r + 1}, column ${c + 1}${isFound ? ", found" : ""}`}
                  aria-pressed={isStart}
                  onClick={() => tap(cell)}
                  className={cx(
                    "slab flex aspect-square min-h-7 items-center justify-center border-r border-b border-rule-soft text-sm font-bold",
                    isStart ? "bg-blazer text-white" : isFound ? "bg-pass-wash text-pass" : "bg-surface text-ink hover:bg-slate-50",
                  )}
                >
                  {letter}
                </button>
              );
            }),
          )}
        </div>
      </div>
      {miss && <p className="text-sm text-muted">That isn&apos;t one of the words. Try another pair of letters.</p>}
      <ul className="flex flex-wrap gap-1.5" aria-label="Words to find">
        {puzzle.words.map((w) => (
          <li key={w}>
            <Badge tone={found[w] ? "pass" : "neutral"} className={found[w] ? "line-through" : undefined}>
              {w}
            </Badge>
          </li>
        ))}
      </ul>
      <p className="text-sm text-slate-700" role="status">
        {done ? "You found every word. Try a new puzzle." : `${Object.keys(found).length} of ${puzzle.words.length} found.`}
      </p>
    </div>
  );
}
