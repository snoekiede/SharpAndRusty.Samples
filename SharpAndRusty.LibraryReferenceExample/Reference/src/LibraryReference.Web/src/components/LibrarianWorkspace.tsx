import { FormEvent } from 'react';
import { formatDate } from '../formatDate';
import { UserLoanHistory } from '../UserLoanHistory';
import type { Book, BorrowedBookRow, OverdueBookRow, User } from '../types';
import { SearchBar } from './SearchBar';

export type LibrarianTab = 'catalogue' | 'users' | 'overdue';

interface LibrarianWorkspaceProps {
  currentUser: User;
  tab: LibrarianTab;
  onTabChange: (tab: LibrarianTab) => void;
  books: Book[];
  searchQuery: string;
  onSearchQueryChange: (value: string) => void;
  onSearchSubmit: (e: FormEvent) => void;
  onSearchClear: () => void;
  editingBookId: number | null;
  bookTitle: string;
  bookAuthor: string;
  bookDescription: string;
  bookYear: string;
  onBookTitleChange: (value: string) => void;
  onBookAuthorChange: (value: string) => void;
  onBookDescriptionChange: (value: string) => void;
  onBookYearChange: (value: string) => void;
  onBookSubmit: (e: FormEvent) => void;
  onEditBook: (book: Book) => void;
  onCancelEditBook: () => void;
  onDeleteBook: (book: Book) => void;
  users: User[];
  newLibName: string;
  newLibEmail: string;
  newLibPassword: string;
  onNewLibNameChange: (value: string) => void;
  onNewLibEmailChange: (value: string) => void;
  onNewLibPasswordChange: (value: string) => void;
  onCreateLibrarian: (e: FormEvent) => void;
  selectedUser: User | null;
  onSelectUser: (user: User) => void;
  onToggleActive: (user: User) => void;
  onDeleteUser: (user: User) => void;
  onReturnRecorded: (
    loanId: number,
    userId: number,
    conflict: boolean,
    isMounted: () => boolean,
  ) => Promise<BorrowedBookRow[] | null>;
  loadAssistedHistory: (userId: number) => Promise<BorrowedBookRow[] | null>;
  beginAssistedReturn: (loanId: number) => boolean;
  endAssistedReturn: (loanId: number) => void;
  pendingLoanIds: number[];
  historyRefresh: number;
  overdue: OverdueBookRow[];
  reminderTarget: OverdueBookRow | null;
  reminderMessage: string;
  onOpenReminder: (item: OverdueBookRow) => void;
  onCloseReminder: () => void;
  onReminderMessageChange: (value: string) => void;
  onSendReminder: (e: FormEvent) => void;
}

export function LibrarianWorkspace({
  currentUser,
  tab,
  onTabChange,
  books,
  searchQuery,
  onSearchQueryChange,
  onSearchSubmit,
  onSearchClear,
  editingBookId,
  bookTitle,
  bookAuthor,
  bookDescription,
  bookYear,
  onBookTitleChange,
  onBookAuthorChange,
  onBookDescriptionChange,
  onBookYearChange,
  onBookSubmit,
  onEditBook,
  onCancelEditBook,
  onDeleteBook,
  users,
  newLibName,
  newLibEmail,
  newLibPassword,
  onNewLibNameChange,
  onNewLibEmailChange,
  onNewLibPasswordChange,
  onCreateLibrarian,
  selectedUser,
  onSelectUser,
  onToggleActive,
  onDeleteUser,
  onReturnRecorded,
  loadAssistedHistory,
  beginAssistedReturn,
  endAssistedReturn,
  pendingLoanIds,
  historyRefresh,
  overdue,
  reminderTarget,
  reminderMessage,
  onOpenReminder,
  onCloseReminder,
  onReminderMessageChange,
  onSendReminder,
}: LibrarianWorkspaceProps) {
  return (
    <>
      <nav className="tabs">
        <button
          className={`tab ${tab === 'catalogue' ? 'active' : ''}`}
          onClick={() => onTabChange('catalogue')}
        >
          Catalogue ({books.length})
        </button>
        <button
          className={`tab ${tab === 'users' ? 'active' : ''}`}
          onClick={() => onTabChange('users')}
        >
          Users &amp; Librarians ({users.length})
        </button>
        <button
          className={`tab ${tab === 'overdue' ? 'active' : ''}`}
          onClick={() => onTabChange('overdue')}
        >
          Overdue &amp; Reminders ({overdue.length})
        </button>
      </nav>

      {tab === 'catalogue' && (
        <div className="grid">
          <section className="card">
            <h2>{editingBookId ? `Edit Book #${editingBookId}` : 'Add Book'}</h2>
            <form onSubmit={onBookSubmit} className="form">
              <label>
                Title
                <input
                  value={bookTitle}
                  onChange={(e) => onBookTitleChange(e.target.value)}
                  placeholder="e.g. Programming Rust"
                />
              </label>
              <label>
                Author
                <input
                  value={bookAuthor}
                  onChange={(e) => onBookAuthorChange(e.target.value)}
                  placeholder="e.g. Jim Blandy"
                />
              </label>
              <label>
                Description (optional)
                <textarea
                  rows={2}
                  value={bookDescription}
                  onChange={(e) => onBookDescriptionChange(e.target.value)}
                  placeholder="Short summary..."
                />
              </label>
              <label>
                Year of Publication (optional)
                <input
                  type="number"
                  value={bookYear}
                  onChange={(e) => onBookYearChange(e.target.value)}
                  placeholder="2026"
                />
              </label>
              <div className="form-actions">
                <button type="submit" className="btn btn-primary">
                  {editingBookId ? 'Save Changes' : 'Add Book'}
                </button>
                {editingBookId && (
                  <button
                    type="button"
                    className="btn btn-secondary"
                    onClick={onCancelEditBook}
                  >
                    Cancel
                  </button>
                )}
              </div>
            </form>
          </section>

          <section className="card">
            <div className="card-header">
              <h2>Catalogue</h2>
              <SearchBar
                searchQuery={searchQuery}
                onSearchQueryChange={onSearchQueryChange}
                onSubmit={onSearchSubmit}
                onClear={onSearchClear}
              />
            </div>

            {books.length === 0 ? (
              <p className="muted">No books found.</p>
            ) : (
              <table className="table">
                <thead>
                  <tr>
                    <th>ID</th>
                    <th>Title &amp; Author</th>
                    <th>Year</th>
                    <th>Status</th>
                    <th>Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {books.map((book) => (
                    <tr key={book.id}>
                      <td>#{book.id}</td>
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
                      <td className="actions-cell">
                        <button
                          className="btn btn-sm btn-secondary"
                          onClick={() => onEditBook(book)}
                        >
                          Edit
                        </button>
                        <button
                          className="btn btn-sm btn-danger"
                          disabled={!book.available}
                          title={
                            book.available
                              ? 'Delete book'
                              : 'Borrowed books cannot be deleted'
                          }
                          onClick={() => onDeleteBook(book)}
                        >
                          Delete
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            )}
          </section>
        </div>
      )}

      {tab === 'users' && (
        <div className="grid">
          <section className="card">
            <h2>Add New Librarian</h2>
            <form onSubmit={onCreateLibrarian} className="form">
              <label>
                Full Name
                <input
                  value={newLibName}
                  onChange={(e) => onNewLibNameChange(e.target.value)}
                  placeholder="New Librarian"
                />
              </label>
              <label>
                Email (Login)
                <input
                  type="email"
                  value={newLibEmail}
                  onChange={(e) => onNewLibEmailChange(e.target.value)}
                  placeholder="librarian2@library.local"
                />
              </label>
              <label>
                Password (min 6 characters)
                <input
                  type="password"
                  value={newLibPassword}
                  onChange={(e) => onNewLibPasswordChange(e.target.value)}
                  placeholder="••••••••"
                />
              </label>
              <button type="submit" className="btn btn-primary">
                Add Librarian
              </button>
            </form>
            <p className="hint">
              You cannot delete or deactivate yourself, and at least one librarian
              must always remain.
            </p>
          </section>

          <section className="card">
            <h2>Users &amp; Librarians</h2>
            <table className="table">
              <thead>
                <tr>
                  <th>ID</th>
                  <th>Full Name &amp; Email</th>
                  <th>Role</th>
                  <th>Status</th>
                  <th>Actions</th>
                </tr>
              </thead>
              <tbody>
                {users.map((user) => {
                  const isSelf = user.id === currentUser.id;
                  return (
                    <tr
                      key={user.id}
                      className={selectedUser?.id === user.id ? 'selected-row' : ''}
                    >
                      <td>#{user.id}</td>
                      <td>
                        <strong>
                          {user.fullName} {isSelf && '(You)'}
                        </strong>
                        <div className="muted">{user.email}</div>
                      </td>
                      <td>
                        <span className="pill pill-role">{user.role}</span>
                      </td>
                      <td>
                        <span
                          className={`pill ${user.isActive ? 'pill-ok' : 'pill-warn'}`}
                        >
                          {user.isActive ? 'Active' : 'Deactivated'}
                        </span>
                      </td>
                      <td className="actions-cell">
                        <button
                          className="btn btn-sm btn-secondary"
                          onClick={() => onSelectUser(user)}
                        >
                          Loan History
                        </button>
                        <button
                          className="btn btn-sm btn-secondary"
                          disabled={isSelf}
                          onClick={() => onToggleActive(user)}
                        >
                          {user.isActive ? 'Deactivate' : 'Activate'}
                        </button>
                        <button
                          className="btn btn-sm btn-danger"
                          disabled={isSelf}
                          onClick={() => onDeleteUser(user)}
                        >
                          Delete
                        </button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>

            {selectedUser && (
              <UserLoanHistory
                key={selectedUser.id}
                user={selectedUser}
                currentUser={currentUser}
                onReturnRecorded={onReturnRecorded}
                loadHistory={loadAssistedHistory}
                beginReturn={beginAssistedReturn}
                endReturn={endAssistedReturn}
                pendingLoanIds={pendingLoanIds}
                historyRefresh={historyRefresh}
              />
            )}
          </section>
        </div>
      )}

      {tab === 'overdue' && (
        <section className="card">
          <h2>Overdue Books</h2>
          {overdue.length === 0 ? (
            <p className="muted">No overdue books right now.</p>
          ) : (
            <table className="table">
              <thead>
                <tr>
                  <th>Book</th>
                  <th>Borrower</th>
                  <th>Borrowed</th>
                  <th>Due Date</th>
                  <th>Action</th>
                </tr>
              </thead>
              <tbody>
                {overdue.map((item) => (
                  <tr key={item.id}>
                    <td>
                      <strong>{item.title}</strong>
                      <div className="muted">{item.author}</div>
                    </td>
                    <td>
                      {item.fullName}
                      <div className="muted">{item.email}</div>
                    </td>
                    <td>{formatDate(item.borrowedAt)}</td>
                    <td>{formatDate(item.dueDate)}</td>
                    <td>
                      <button
                        className="btn btn-sm btn-primary"
                        onClick={() => onOpenReminder(item)}
                      >
                        Send Reminder
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </section>
      )}

      {reminderTarget && (
        <div className="modal-backdrop" onClick={onCloseReminder}>
          <div className="modal card" onClick={(e) => e.stopPropagation()}>
            <h2>Send Reminder to {reminderTarget.fullName}</h2>
            <p className="muted">
              Overdue book: <strong>{reminderTarget.title}</strong>
            </p>
            <form onSubmit={onSendReminder} className="form">
              <label>
                Reminder Message
                <textarea
                  rows={3}
                  value={reminderMessage}
                  onChange={(e) => onReminderMessageChange(e.target.value)}
                />
              </label>
              <div className="form-actions">
                <button type="submit" className="btn btn-primary">
                  Send Reminder
                </button>
                <button
                  type="button"
                  className="btn btn-secondary"
                  onClick={onCloseReminder}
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
