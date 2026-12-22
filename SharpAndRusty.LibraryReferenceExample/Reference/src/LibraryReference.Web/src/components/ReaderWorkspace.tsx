import { FormEvent } from 'react';
import { formatDate } from '../formatDate';
import type { Book, BorrowedBookRow, Reminder } from '../types';
import { SearchBar } from './SearchBar';

export type ReaderTab = 'catalogue' | 'loans' | 'reminders';

interface ReaderWorkspaceProps {
  tab: ReaderTab;
  onTabChange: (tab: ReaderTab) => void;
  books: Book[];
  searchQuery: string;
  onSearchQueryChange: (value: string) => void;
  onSearchSubmit: (e: FormEvent) => void;
  onSearchClear: () => void;
  borrowingBook: Book | null;
  borrowDays: string;
  onOpenBorrow: (book: Book) => void;
  onCloseBorrow: () => void;
  onBorrowDaysChange: (value: string) => void;
  onBorrowSubmit: (e: FormEvent) => void;
  myActiveLoans: BorrowedBookRow[];
  myHistory: BorrowedBookRow[];
  returningLoan: number | null;
  resolvedLoanIds: number[];
  onReturnBook: (loan: BorrowedBookRow) => void;
  myReminders: Reminder[];
  onMarkReminderRead: (id: number) => void;
}

export function ReaderWorkspace({
  tab,
  onTabChange,
  books,
  searchQuery,
  onSearchQueryChange,
  onSearchSubmit,
  onSearchClear,
  borrowingBook,
  borrowDays,
  onOpenBorrow,
  onCloseBorrow,
  onBorrowDaysChange,
  onBorrowSubmit,
  myActiveLoans,
  myHistory,
  returningLoan,
  resolvedLoanIds,
  onReturnBook,
  myReminders,
  onMarkReminderRead,
}: ReaderWorkspaceProps) {
  const unreadReminders = myReminders.filter((r) => !r.readAt);

  return (
    <>
      {unreadReminders.length > 0 && (
        <section className="banner banner-reminder" role="status">
          <div style={{ width: '100%' }}>
            <strong>
              You have {unreadReminders.length} unread reminder
              {unreadReminders.length > 1 ? 's' : ''} from the library:
            </strong>
            <ul className="reminder-list">
              {unreadReminders.map((r) => (
                <li key={r.id}>
                  <span>
                    {r.bookTitle ? `[${r.bookTitle}] ` : ''}
                    {r.message}{' '}
                    <em className="muted">
                      — {r.sentByName} ({formatDate(r.createdAt)})
                    </em>
                  </span>
                  <button
                    className="btn btn-sm btn-secondary"
                    onClick={() => onMarkReminderRead(r.id)}
                  >
                    Mark Read
                  </button>
                </li>
              ))}
            </ul>
          </div>
        </section>
      )}

      <nav className="tabs">
        <button
          className={`tab ${tab === 'catalogue' ? 'active' : ''}`}
          onClick={() => onTabChange('catalogue')}
        >
          Catalogue ({books.length})
        </button>
        <button
          className={`tab ${tab === 'loans' ? 'active' : ''}`}
          onClick={() => onTabChange('loans')}
        >
          My Loans ({myActiveLoans.length})
        </button>
        <button
          className={`tab ${tab === 'reminders' ? 'active' : ''}`}
          onClick={() => onTabChange('reminders')}
        >
          Reminders ({unreadReminders.length} unread)
        </button>
      </nav>

      {tab === 'catalogue' && (
        <section className="card">
          <div className="card-header">
            <h2>Library Catalogue</h2>
            <SearchBar
              searchQuery={searchQuery}
              onSearchQueryChange={onSearchQueryChange}
              onSubmit={onSearchSubmit}
              onClear={onSearchClear}
            />
          </div>

          {books.length === 0 ? (
            <p className="muted">No books in the catalogue yet.</p>
          ) : (
            <table className="table">
              <thead>
                <tr>
                  <th>Title &amp; Author</th>
                  <th>Year</th>
                  <th>Status</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {books.map((book) => (
                  <tr key={book.id}>
                    <td>
                      <strong>{book.title}</strong>
                      <div className="muted">{book.author}</div>
                      {book.description && (
                        <div className="small">{book.description}</div>
                      )}
                    </td>
                    <td>{book.yearOfPublication ?? '—'}</td>
                    <td>
                      <span
                        className={`pill ${book.available ? 'pill-ok' : 'pill-warn'}`}
                      >
                        {book.available ? 'Available' : 'Borrowed'}
                      </span>
                    </td>
                    <td>
                      {book.available ? (
                        <button
                          className="btn btn-sm btn-primary"
                          onClick={() => onOpenBorrow(book)}
                        >
                          Borrow
                        </button>
                      ) : (
                        <span className="muted">Unavailable</span>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
      )}

      {tab === 'loans' && (
        <section className="card">
          <h2>My Active Loans</h2>
          {myActiveLoans.length === 0 ? (
            <p className="muted">You have no active loans.</p>
          ) : (
            <table className="table">
              <thead>
                <tr>
                  <th>Book</th>
                  <th>Borrowed</th>
                  <th>Due</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {myActiveLoans.map((loan) => (
                  <tr key={loan.id}>
                    <td>
                      <strong>{loan.title}</strong>
                      <div className="muted">{loan.author}</div>
                    </td>
                    <td>{formatDate(loan.borrowedAt)}</td>
                    <td>{formatDate(loan.dueDate)}</td>
                    <td>
                      <button
                        className="btn btn-sm btn-primary"
                        disabled={
                          returningLoan !== null || resolvedLoanIds.includes(loan.id)
                        }
                        onClick={() => onReturnBook(loan)}
                      >
                        Return
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}

          <div className="subpanel">
            <h3>My Complete Loan History</h3>
            {myHistory.length === 0 ? (
              <p className="muted">No borrowing history yet.</p>
            ) : (
              <table className="table">
                <thead>
                  <tr>
                    <th>Book</th>
                    <th>Borrowed</th>
                    <th>Due</th>
                    <th>Returned</th>
                  </tr>
                </thead>
                <tbody>
                  {myHistory.map((row) => (
                    <tr key={row.id}>
                      <td>
                        <strong>{row.title}</strong>
                        <div className="muted">{row.author}</div>
                      </td>
                      <td>{formatDate(row.borrowedAt)}</td>
                      <td>{formatDate(row.dueDate)}</td>
                      <td>
                        {row.returnedAt ? (
                          formatDate(row.returnedAt)
                        ) : (
                          <span className="pill pill-warn">Active</span>
                        )}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </div>
        </section>
      )}

      {tab === 'reminders' && (
        <section className="card">
          <h2>My Reminders</h2>
          {myReminders.length === 0 ? (
            <p className="muted">You have no reminders.</p>
          ) : (
            <table className="table">
              <thead>
                <tr>
                  <th>Book</th>
                  <th>Message</th>
                  <th>From</th>
                  <th>Sent</th>
                  <th>Status</th>
                </tr>
              </thead>
              <tbody>
                {myReminders.map((r) => (
                  <tr key={r.id}>
                    <td>{r.bookTitle ?? 'General'}</td>
                    <td>{r.message}</td>
                    <td>{r.sentByName}</td>
                    <td>{formatDate(r.createdAt)}</td>
                    <td>
                      {r.readAt ? (
                        <span className="pill pill-ok">
                          Read {formatDate(r.readAt)}
                        </span>
                      ) : (
                        <button
                          className="btn btn-sm btn-primary"
                          onClick={() => onMarkReminderRead(r.id)}
                        >
                          Mark Read
                        </button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
      )}

      {borrowingBook && (
        <div className="modal-backdrop" onClick={onCloseBorrow}>
          <div className="modal card" onClick={(e) => e.stopPropagation()}>
            <h2>Borrow &ldquo;{borrowingBook.title}&rdquo;</h2>
            <form onSubmit={onBorrowSubmit} className="form">
              <label>
                Loan Duration (days, 0 = default 14)
                <input
                  type="number"
                  value={borrowDays}
                  onChange={(e) => onBorrowDaysChange(e.target.value)}
                />
              </label>
              <div className="form-actions">
                <button type="submit" className="btn btn-primary">
                  Confirm Borrow
                </button>
                <button
                  type="button"
                  className="btn btn-secondary"
                  onClick={onCloseBorrow}
                >
                  Cancel
                </button>
              </div>
            </form>
          </div>
        </div>
      )}
    </>
  );
}
