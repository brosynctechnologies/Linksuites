"use client";

import { useState, type FormEvent } from "react";
import { api } from "@/lib/api";
import { useAuth } from "@/lib/auth";
import { formatDay, lagosToday } from "@/lib/format";
import { useAction } from "@/lib/mutate";
import { can } from "@/lib/roles";
import { qs, useApi } from "@/lib/use-api";
import { useDebounced } from "@/lib/use-debounced";
import type { StaffMeDto } from "@/lib/types/communication";
import type { LibraryBookDetailDto, LibraryBookDto, LibraryBorrowerDto, LibraryLoanDto } from "@/lib/types/operations";
import {
  ApiErrorView,
  Badge,
  Button,
  Checkbox,
  EmptyState,
  ErrorBox,
  Input,
  Modal,
  NoAccess,
  PageHeader,
  PageLoader,
  RuledSheet,
  SearchField,
  Segmented,
  ruledRowClass,
} from "@/components/ui";
import { money, nairaInput, parseNaira } from "../fees/fees-shared";

type View = "loans" | "catalogue";
type LoanFilter = "open" | "overdue" | "returned";

/** The library: loans and returns, then the catalogue. For the librarian (a duty set on the Staff page) and leadership. */
export default function LibraryPage() {
  const auth = useAuth();
  const me = useApi<StaffMeDto>(auth?.tenant ? "/api/school/staff/me" : null);
  const [view, setView] = useState<View>("loans");
  if (!me.data && !me.error) return <PageLoader />;
  if (me.error) return <ApiErrorView error={me.error} onRetry={me.reload} />;
  if (!can(auth?.tenant?.role, "school.manage") && !me.data?.isLibrarian)
    return <NoAccess text="The library is for the librarian and the principal. The principal can make you the librarian on the Staff page." />;

  return (
    <div className="min-w-0 space-y-4">
      <PageHeader title="Library" subtitle="Lend books, take them back and keep the catalogue. Overdue books remind the parents by email." />
      <Segmented
        label="Library"
        className="max-w-sm"
        value={view}
        onChange={setView}
        items={[
          { value: "loans", label: "Loans" },
          { value: "catalogue", label: "Catalogue" },
        ]}
      />
      {view === "loans" ? <Loans /> : <Catalogue />}
    </div>
  );
}

// ---------- Loans ----------

function Loans() {
  const [filter, setFilter] = useState<LoanFilter>("open");
  const loans = useApi<LibraryLoanDto[]>(`/api/school/library/loans${qs({ status: filter })}`);
  const [lending, setLending] = useState(false);
  const [returning, setReturning] = useState<LibraryLoanDto | null>(null);
  const [fining, setFining] = useState<LibraryLoanDto | null>(null);

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <Segmented
          label="Which loans"
          className="w-full max-w-md"
          value={filter}
          onChange={setFilter}
          items={[
            { value: "open", label: "Out now" },
            { value: "overdue", label: "Overdue" },
            { value: "returned", label: "Returned" },
          ]}
        />
        <Button onClick={() => setLending(true)}>Lend a book</Button>
      </div>
      {loans.error && <ApiErrorView error={loans.error} onRetry={loans.reload} />}
      {!loans.data && !loans.error && <PageLoader />}
      {loans.data && loans.data.length === 0 && (
        <EmptyState title={filter === "returned" ? "No returns yet" : filter === "overdue" ? "Nothing overdue" : "No books are out"} />
      )}
      {loans.data && loans.data.length > 0 && (
        <RuledSheet
          label="Loans"
          busy={loans.loading}
          template="minmax(0,1.4fr) minmax(0,1fr) 8rem auto"
          head={[{ label: "Book" }, { label: "Borrower" }, { label: "Due" }, { label: "" }]}
        >
          {loans.data.map((l) => (
            <li key={l.id} className={ruledRowClass}>
              <span className="min-w-0">
                <span className="block font-bold break-words text-ink">{l.title}</span>
                {l.accessionNo && <span className="tnum block text-xs text-muted">No. {l.accessionNo}</span>}
              </span>
              <span className="min-w-0 text-sm">
                <span className="block break-words">{l.borrower}</span>
                <span className="block text-xs text-muted">{l.borrowerKind === "Staff" ? "Staff" : (l.className ?? "Student")}</span>
              </span>
              <span className="tnum text-sm">
                {l.returnedOn ? `Back ${formatDay(l.returnedOn)}` : formatDay(l.dueOn)}
                {l.daysOverdue > 0 && (
                  <Badge tone="brick" className="ml-1">
                    {l.daysOverdue} {l.daysOverdue === 1 ? "day" : "days"} late
                  </Badge>
                )}
                {l.fineMinor ? <span className="block text-xs text-muted">Fine {money(l.fineMinor)}</span> : null}
              </span>
              <span className="flex flex-wrap justify-end gap-1">
                {!l.returnedOn && (
                  <Button variant="secondary" className="px-3" onClick={() => setReturning(l)}>
                    Return
                  </Button>
                )}
                {l.borrowerKind === "Student" && (
                  <Button variant="ghost" className="px-2.5" onClick={() => setFining(l)}>
                    {l.fineMinor ? "Change fine" : "Fine"}
                  </Button>
                )}
              </span>
            </li>
          ))}
        </RuledSheet>
      )}
      {lending && (
        <LendDialog
          onClose={() => setLending(false)}
          onDone={() => {
            setLending(false);
            loans.reload();
          }}
        />
      )}
      {returning && (
        <FineDialog
          loan={returning}
          mode="return"
          onClose={() => setReturning(null)}
          onDone={() => {
            setReturning(null);
            loans.reload();
          }}
        />
      )}
      {fining && (
        <FineDialog
          loan={fining}
          mode="fine"
          onClose={() => setFining(null)}
          onDone={() => {
            setFining(null);
            loans.reload();
          }}
        />
      )}
    </div>
  );
}

function LendDialog({ onClose, onDone }: { onClose: () => void; onDone: () => void }) {
  const [bookQ, setBookQ] = useState("");
  const [book, setBook] = useState<LibraryBookDto | null>(null);
  const [copyId, setCopyId] = useState("");
  const [who, setWho] = useState("");
  const [borrower, setBorrower] = useState<LibraryBorrowerDto | null>(null);
  const [due, setDue] = useState(() => {
    const d = new Date(`${lagosToday()}T00:00:00Z`);
    d.setUTCDate(d.getUTCDate() + 14);
    return d.toISOString().slice(0, 10);
  });
  const bookSearch = useDebounced(bookQ);
  const whoSearch = useDebounced(who);
  const books = useApi<LibraryBookDto[]>(!book && bookSearch.trim().length >= 2 ? `/api/school/library/books${qs({ q: bookSearch.trim() })}` : null);
  const detail = useApi<LibraryBookDetailDto>(book ? `/api/school/library/books/${book.id}` : null);
  const people = useApi<LibraryBorrowerDto[]>(!borrower && whoSearch.trim().length >= 2 ? `/api/school/library/borrowers${qs({ q: whoSearch.trim() })}` : null);
  const { busy, error, run } = useAction();
  const free = (detail.data?.copies ?? []).filter((c) => !c.withdrawn && !c.loanId);

  async function submit(e: FormEvent) {
    e.preventDefault();
    const chosen = copyId || free[0]?.id;
    if (!chosen || !borrower) return;
    const body = {
      copyId: chosen,
      studentId: borrower.kind === "Student" ? borrower.id : null,
      staffId: borrower.kind === "Staff" ? borrower.id : null,
      dueOn: due,
    };
    if ((await run(() => api("/api/school/library/loans", { method: "POST", body }))).ok) onDone();
  }

  return (
    <Modal open title="Lend a book" onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        {!book ? (
          <>
            <SearchField id="lend-book" label="Find the book" value={bookQ} onChange={setBookQ} placeholder="Title, author or accession number" />
            {books.data && books.data.length === 0 && <p className="text-sm text-muted">No book matches.</p>}
            <ul className="space-y-1">
              {(books.data ?? []).slice(0, 8).map((b) => (
                <li key={b.id}>
                  <button type="button" className="w-full rounded-control px-3 py-2 text-left text-sm hover:bg-slate-50 disabled:text-faint" disabled={b.available === 0} onClick={() => setBook(b)}>
                    <span className="font-bold">{b.title}</span> <span className="text-muted">({b.available} of {b.copies} in)</span>
                  </button>
                </li>
              ))}
            </ul>
          </>
        ) : (
          <div className="space-y-2">
            <p className="text-sm">
              <span className="font-bold">{book.title}</span>{" "}
              <button type="button" className="text-blazer underline underline-offset-2" onClick={() => setBook(null)}>
                Change
              </button>
            </p>
            {detail.data && free.length === 0 && <p className="text-sm text-brick">Every copy is out or withdrawn.</p>}
            {free.length > 1 && (
              <label className="block text-sm">
                <span className="mb-1 block font-bold">Copy</span>
                <select className="w-full rounded-control border border-rule px-3 py-2" value={copyId || free[0].id} onChange={(e) => setCopyId(e.target.value)}>
                  {free.map((c, i) => (
                    <option key={c.id} value={c.id}>
                      {c.accessionNo ? `No. ${c.accessionNo}` : `Copy ${i + 1}`}
                    </option>
                  ))}
                </select>
              </label>
            )}
          </div>
        )}
        {!borrower ? (
          <>
            <SearchField id="lend-who" label="Find the borrower" value={who} onChange={setWho} placeholder="Student or staff name, admission number" />
            {people.data && people.data.length === 0 && <p className="text-sm text-muted">Nobody matches.</p>}
            <ul className="space-y-1">
              {(people.data ?? []).map((p) => (
                <li key={`${p.kind}-${p.id}`}>
                  <button type="button" className="w-full rounded-control px-3 py-2 text-left text-sm hover:bg-slate-50" onClick={() => setBorrower(p)}>
                    <span className="font-bold">{p.name}</span> <span className="text-muted">{p.kind === "Staff" ? `Staff, ${p.detail}` : p.detail}</span>
                  </button>
                </li>
              ))}
            </ul>
          </>
        ) : (
          <p className="text-sm">
            Borrower: <span className="font-bold">{borrower.name}</span>{" "}
            <button type="button" className="text-blazer underline underline-offset-2" onClick={() => setBorrower(null)}>
              Change
            </button>
          </p>
        )}
        <Input label="Due back" type="date" value={due} onChange={(e) => setDue(e.target.value)} error={error?.field("dueOn")} />
        <ErrorBox error={error && !error.field("dueOn") ? error : null} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy} disabled={!book || !borrower || free.length === 0}>
            Lend
          </Button>
        </div>
      </form>
    </Modal>
  );
}

function FineDialog({ loan, mode, onClose, onDone }: { loan: LibraryLoanDto; mode: "return" | "fine"; onClose: () => void; onDone: () => void }) {
  const [amount, setAmount] = useState(loan.fineMinor ? nairaInput(loan.fineMinor) : "");
  const [note, setNote] = useState(loan.fineNote ?? "");
  const [charge, setCharge] = useState(mode === "fine" || loan.daysOverdue > 0);
  const [problem, setProblem] = useState<string | null>(null);
  const { busy, error, run } = useAction();
  const student = loan.borrowerKind === "Student";

  async function submit(e: FormEvent) {
    e.preventDefault();
    setProblem(null);
    let fineMinor = 0;
    if (student && charge && amount.trim() !== "" && amount.trim() !== "0") {
      const parsed = parseNaira(amount);
      if (parsed === null) {
        setProblem("Enter the fine in naira, such as 500.");
        return;
      }
      fineMinor = parsed;
    }
    const ok =
      mode === "return"
        ? await run(() => api(`/api/school/library/loans/${loan.id}/return`, { method: "POST", body: { fineMinor: fineMinor || null, fineNote: note.trim() || null } }))
        : await run(() => api(`/api/school/library/loans/${loan.id}/fine`, { method: "PUT", body: { fineMinor, note: note.trim() || null } }));
    if (ok.ok) onDone();
  }

  return (
    <Modal open title={mode === "return" ? `Return ${loan.title}` : `Fine for ${loan.title}`} onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        <p className="text-sm text-muted">
          {loan.borrower}, due {formatDay(loan.dueOn)}
          {loan.daysOverdue > 0 ? `, ${loan.daysOverdue} ${loan.daysOverdue === 1 ? "day" : "days"} late` : ""}.
        </p>
        {student && mode === "return" && <Checkbox checked={charge} onChange={setCharge} label="Charge a fine on the student's fee invoice" />}
        {student && charge && (
          <>
            <Input
              label="Fine (₦)"
              inputMode="decimal"
              value={amount}
              onChange={(e) => setAmount(e.target.value)}
              error={problem ?? error?.field("fineMinor")}
              hint={mode === "fine" ? "Enter 0 to remove the fine from the invoice." : "It goes on this term's invoice as a library fine."}
            />
            <Input label="Reason (optional)" value={note} onChange={(e) => setNote(e.target.value)} error={error?.field("note") ?? error?.field("fineNote")} />
          </>
        )}
        <ErrorBox error={error && !error.field("fineMinor") ? error : null} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy}>
            {mode === "return" ? "Mark returned" : "Save fine"}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

// ---------- Catalogue ----------

function Catalogue() {
  const [q, setQ] = useState("");
  const search = useDebounced(q);
  const books = useApi<LibraryBookDto[]>(`/api/school/library/books${qs({ q: search.trim() || undefined })}`);
  const [adding, setAdding] = useState(false);
  const [open, setOpen] = useState<string | null>(null);

  return (
    <div className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <SearchField id="library-q" label="Search the catalogue" value={q} onChange={setQ} placeholder="Title, author, ISBN or accession number" className="w-full max-w-md" />
        <Button onClick={() => setAdding(true)}>Add a book</Button>
      </div>
      {books.error && <ApiErrorView error={books.error} onRetry={books.reload} />}
      {!books.data && !books.error && <PageLoader />}
      {books.data && books.data.length === 0 && (
        <EmptyState title={search ? "No book matches" : "The catalogue is empty"} text={search ? undefined : "Add the books the library holds. Accession numbers are optional."} />
      )}
      {books.data && books.data.length > 0 && (
        <RuledSheet label="Books" busy={books.loading} template="minmax(0,1.6fr) minmax(0,1fr) 7rem" head={[{ label: "Title" }, { label: "Author" }, { label: "In", align: "right" }]}>
          {books.data.map((b) => (
            <li key={b.id} className={ruledRowClass}>
              <button type="button" className="min-w-0 text-left font-bold break-words text-blazer underline-offset-2 hover:underline" onClick={() => setOpen(b.id)}>
                {b.title}
              </button>
              <span className="hidden text-sm text-muted md:block">{b.author ?? ""}</span>
              <span className="tnum text-sm md:text-right">
                {b.available} of {b.copies}
              </span>
            </li>
          ))}
        </RuledSheet>
      )}
      {adding && (
        <BookDialog
          onClose={() => setAdding(false)}
          onDone={() => {
            setAdding(false);
            books.reload();
          }}
        />
      )}
      {open && (
        <CopiesDialog
          bookId={open}
          onClose={() => {
            setOpen(null);
            books.reload();
          }}
        />
      )}
    </div>
  );
}

function BookDialog({ book, onClose, onDone }: { book?: LibraryBookDetailDto; onClose: () => void; onDone: () => void }) {
  const [title, setTitle] = useState(book?.title ?? "");
  const [author, setAuthor] = useState(book?.author ?? "");
  const [isbn, setIsbn] = useState(book?.isbn ?? "");
  const [category, setCategory] = useState(book?.category ?? "");
  const [copies, setCopies] = useState("1");
  const [accession, setAccession] = useState("");
  const { busy, error, run } = useAction();

  async function submit(e: FormEvent) {
    e.preventDefault();
    const numbers = accession.split(/[\n,]/).map((s) => s.trim()).filter(Boolean);
    const body = { title, author, isbn, category, copies: numbers.length > 0 ? null : Number(copies) || 1, accessionNos: numbers };
    const done = book
      ? await run(() => api(`/api/school/library/books/${book.id}`, { method: "PUT", body }))
      : await run(() => api("/api/school/library/books", { method: "POST", body }));
    if (done.ok) onDone();
  }

  const fields = ["title", "author", "isbn", "category", "copies", "accessionNos"];
  return (
    <Modal open title={book ? "Edit book" : "Add a book"} onClose={onClose}>
      <form onSubmit={submit} className="space-y-4">
        <Input label="Title" value={title} onChange={(e) => setTitle(e.target.value)} error={error?.field("title")} required />
        <Input label="Author (optional)" value={author} onChange={(e) => setAuthor(e.target.value)} error={error?.field("author")} />
        <div className="grid gap-4 sm:grid-cols-2">
          <Input label="ISBN (optional)" value={isbn} onChange={(e) => setIsbn(e.target.value)} error={error?.field("isbn")} />
          <Input label="Category (optional)" value={category} onChange={(e) => setCategory(e.target.value)} error={error?.field("category")} />
        </div>
        {!book && (
          <>
            <Input
              label="Accession numbers (optional)"
              value={accession}
              onChange={(e) => setAccession(e.target.value)}
              error={error?.field("accessionNos")}
              hint="One per copy, separated by commas. Leave empty to add unnumbered copies."
            />
            {accession.trim() === "" && (
              <Input label="Number of copies" type="number" min={1} max={100} value={copies} onChange={(e) => setCopies(e.target.value)} error={error?.field("copies")} />
            )}
          </>
        )}
        <ErrorBox error={error && !fields.some((f) => error.field(f)) ? error : null} />
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" loading={busy}>
            Save
          </Button>
        </div>
      </form>
    </Modal>
  );
}

function CopiesDialog({ bookId, onClose }: { bookId: string; onClose: () => void }) {
  const book = useApi<LibraryBookDetailDto>(`/api/school/library/books/${bookId}`);
  const [accession, setAccession] = useState("");
  const [editing, setEditing] = useState(false);
  const action = useAction();
  const b = book.data;

  async function addCopy(e: FormEvent) {
    e.preventDefault();
    const done = await action.run(() => api<LibraryBookDetailDto>(`/api/school/library/books/${bookId}/copies`, { method: "POST", body: { accessionNo: accession.trim() || null } }));
    if (done.ok) {
      setAccession("");
      book.setData(done.data);
    }
  }

  async function withdraw(copyId: string, accessionNo: string | null, withdrawn: boolean) {
    const done = await action.run(() => api<LibraryBookDetailDto>(`/api/school/library/copies/${copyId}`, { method: "PUT", body: { accessionNo, withdrawn } }));
    if (done.ok) book.setData(done.data);
  }

  async function remove() {
    if (!window.confirm("Delete this book from the catalogue?")) return;
    if ((await action.run(() => api(`/api/school/library/books/${bookId}`, { method: "DELETE" }))).ok) onClose();
  }

  if (editing && b) return <BookDialog book={b} onClose={() => setEditing(false)} onDone={() => { setEditing(false); book.reload(); }} />;
  return (
    <Modal open title={b?.title ?? "Book"} onClose={onClose} wide>
      <div className="space-y-4">
        {book.error && <ApiErrorView error={book.error} onRetry={book.reload} />}
        {!b && !book.error && <PageLoader />}
        {b && (
          <>
            <p className="text-sm text-muted">{[b.author, b.category, b.isbn && `ISBN ${b.isbn}`].filter(Boolean).join(", ") || "No details yet."}</p>
            <ErrorBox error={action.error} />
            <RuledSheet label="Copies">
              {b.copies.map((c, i) => (
                <li key={c.id} className="ruled-pad flex flex-wrap items-center justify-between gap-2 py-2.5">
                  <span className="text-sm">
                    <span className="font-bold">{c.accessionNo ? `No. ${c.accessionNo}` : `Copy ${i + 1}`}</span>{" "}
                    {c.withdrawn ? (
                      <Badge>Withdrawn</Badge>
                    ) : c.loanId ? (
                      <span className="text-muted">
                        with {c.borrower}, due {formatDay(c.dueOn)}
                      </span>
                    ) : (
                      <Badge tone="pass">In</Badge>
                    )}
                  </span>
                  {!c.loanId && (
                    <Button variant="ghost" className="px-2.5" onClick={() => withdraw(c.id, c.accessionNo, !c.withdrawn)}>
                      {c.withdrawn ? "Put back" : "Withdraw"}
                    </Button>
                  )}
                </li>
              ))}
            </RuledSheet>
            <form onSubmit={addCopy} className="flex flex-wrap items-end gap-2">
              <Input label="Accession number for a new copy (optional)" value={accession} onChange={(e) => setAccession(e.target.value)} className="min-w-56 flex-1" />
              <Button type="submit" variant="secondary" loading={action.busy}>
                Add a copy
              </Button>
            </form>
            <div className="flex flex-wrap justify-between gap-2">
              <Button variant="danger" onClick={remove}>
                Delete book
              </Button>
              <Button variant="secondary" onClick={() => setEditing(true)}>
                Edit details
              </Button>
            </div>
          </>
        )}
      </div>
    </Modal>
  );
}
