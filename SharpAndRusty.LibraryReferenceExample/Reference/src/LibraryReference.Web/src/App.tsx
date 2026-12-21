import { FormEvent, useCallback, useEffect, useRef, useState } from 'react';
import { api, API_BASE_URL, ApiError, getStoredToken, setStoredToken } from './api';
import { formatDate } from './formatDate';
import { UserLoanHistory } from './UserLoanHistory';
import type { Book, BorrowedBookRow, OverdueBookRow, Reminder, User } from './types';

type LibrarianTab = 'catalogue' | 'users' | 'overdue';
type ReaderTab = 'catalogue' | 'loans' | 'reminders';
type AuthMode = 'login' | 'register';

interface BannerError {
  status?: number;
  message: string;
  details: string[];
}

export default function App() {
  const [apiHealthy, setApiHealthy] = useState<boolean | null>(null);
  const [initialized, setInitialized] = useState<boolean | null>(null);
  const [currentUser, setCurrentUser] = useState<User | null>(null);
  const [authMode, setAuthMode] = useState<AuthMode>('login');

  const [librarianTab, setLibrarianTab] = useState<LibrarianTab>('catalogue');
  const [readerTab, setReaderTab] = useState<ReaderTab>('catalogue');

  const [error, setError] = useState<BannerError | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  // Auth form fields
  const [authFullName, setAuthFullName] = useState('');
  const [authEmail, setAuthEmail] = useState('');
  const [authPassword, setAuthPassword] = useState('');
  const [setupSecret, setSetupSecret] = useState('');

  // Catalogue state
  const [searchQuery, setSearchQuery] = useState('');
  const [books, setBooks] = useState<Book[]>([]);
  const [editingBookId, setEditingBookId] = useState<number | null>(null);
  const [editingBookVersion, setEditingBookVersion] = useState<number | null>(null);
  const [bookTitle, setBookTitle] = useState('');
  const [bookAuthor, setBookAuthor] = useState('');
  const [bookDescription, setBookDescription] = useState('');
  const [bookYear, setBookYear] = useState('');

  // Borrow modal (Reader)
  const [borrowingBook, setBorrowingBook] = useState<Book | null>(null);
  const [borrowDays, setBorrowDays] = useState('14');

  // Librarian: Users, Overdue, Reminders
  const [users, setUsers] = useState<User[]>([]);
  const [newLibName, setNewLibName] = useState('');
  const [newLibEmail, setNewLibEmail] = useState('');
  const [newLibPassword, setNewLibPassword] = useState('');
  const [selectedUser, setSelectedUser] = useState<User | null>(null);
  const [overdue, setOverdue] = useState<OverdueBookRow[]>([]);
  const [reminderTarget, setReminderTarget] = useState<OverdueBookRow | null>(null);
  const [reminderMessage, setReminderMessage] = useState('');

  // Reader: Loans & Reminders
  const [myActiveLoans, setMyActiveLoans] = useState<BorrowedBookRow[]>([]);
  const [myHistory, setMyHistory] = useState<BorrowedBookRow[]>([]);
  const [myReminders, setMyReminders] = useState<Reminder[]>([]);
  const [returningLoan, setReturningLoan] = useState<number | null>(null);
  const [resolvedLoanIds, setResolvedLoanIds] = useState<number[]>([]);
  const returnInFlight = useRef(false);
  const sessionRevision = useRef(0);
  const requests = useRef({ books: 0, reader: 0, overdue: 0 });
  const assistedInFlight = useRef(new Set<number>());
  const [assistedLoanIds, setAssistedLoanIds] = useState<number[]>([]);
  const [assistedResolvedIds, setAssistedResolvedIds] = useState<number[]>([]);
  const [historyRefresh, setHistoryRefresh] = useState(0);
  const historyVersions = useRef(new Map<number, number>());
  const assistedConflicts = useRef(new Set<number>());
  const assistedWorkspaceReady = useRef(new Set<number>());

  const handleError = (err: unknown) => {
    setNotice(null);
    if (err instanceof ApiError) {
      setError({ status: err.status, message: err.message, details: err.details });
    } else if (err instanceof Error) {
      setError({ message: err.message, details: [] });
    } else {
      setError({ message: 'Unexpected error', details: [] });
    }
  };

  const showNotice = (msg: string) => {
    setError(null);
    setNotice(msg);
  };

  const loadBooks = useCallback(async (search?: string) => {
    const session = sessionRevision.current;
    const version = ++requests.current.books;
    try {
      const list = await api.listBooks(search);
      if (session === sessionRevision.current && version === requests.current.books) setBooks(list);
    } catch (err) {
      if (session === sessionRevision.current && version === requests.current.books) handleError(err);
    }
  }, []);

  const loadWorkspaceData = useCallback(
    async (user: User, search?: string) => {
      const session = sessionRevision.current;
      const bookVersion = ++requests.current.books;
      const readerVersion = ++requests.current.reader;
      const overdueVersion = ++requests.current.overdue;
      try {
        if (user.role === 'Librarian') {
          const [bookList, userList, overdueList] = await Promise.all([
            api.listBooks(search),
            api.listUsers(),
            api.getOverdueBooks(),
          ]);
          if (session !== sessionRevision.current) return;
          if (bookVersion === requests.current.books) setBooks(bookList);
          setUsers(userList);
          if (overdueVersion === requests.current.overdue) setOverdue(overdueList);
        } else {
          const [bookList, activeLoans, history, reminders] = await Promise.all([
            api.listBooks(search),
            api.getMyBorrowedBooks(),
            api.getMyHistory(),
            api.getMyReminders(),
          ]);
          if (session !== sessionRevision.current) return;
          if (bookVersion === requests.current.books) setBooks(bookList);
          if (readerVersion === requests.current.reader) {
            setMyActiveLoans(activeLoans);
            setMyHistory(history);
          }
          setMyReminders(reminders);
        }
      } catch (err) {
        if (session === sessionRevision.current) handleError(err);
      }
    },
    []
  );

  // Initial boot: check API health, whether an initial librarian exists, and restore session if present
  useEffect(() => {
    let active = true;
    const session = sessionRevision.current;
    (async () => {
      const healthy = await api.checkReady();
      if (!active || session !== sessionRevision.current) return;
      setApiHealthy(healthy);

      try {
        const status = await api.getAuthStatus();
        if (!active || session !== sessionRevision.current) return;
        setInitialized(status.initialized);

        if (status.initialized && getStoredToken()) {
          try {
            const me = await api.getMe();
            if (!active || session !== sessionRevision.current) return;
            setCurrentUser(me);
            await loadWorkspaceData(me);
          } catch {
            if (active && session === sessionRevision.current) setStoredToken(null);
          }
        }
      } catch (err) {
        if (active && session === sessionRevision.current) handleError(err);
      }
    })();

    return () => {
      active = false;
    };
  }, [loadWorkspaceData]);

  const clearAuthForm = () => {
    setAuthFullName('');
    setAuthEmail('');
    setAuthPassword('');
    setSetupSecret('');
  };

  const handleInitialSetup = async (e: FormEvent) => {
    e.preventDefault();
    const session = ++sessionRevision.current;
    try {
      const auth = await api.setupInitialLibrarian(authFullName, authEmail, authPassword, setupSecret);
      if (session !== sessionRevision.current) return;
      setStoredToken(auth.token);
      setInitialized(true);
      setCurrentUser(auth.user);
      clearAuthForm();
      showNotice(`Welcome, ${auth.user.fullName}! Your initial Librarian account is ready.`);
      await loadWorkspaceData(auth.user);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleLogin = async (e: FormEvent) => {
    e.preventDefault();
    const session = ++sessionRevision.current;
    try {
      const auth = await api.login(authEmail, authPassword);
      if (session !== sessionRevision.current) return;
      setStoredToken(auth.token);
      setCurrentUser(auth.user);
      clearAuthForm();
      setError(null);
      setNotice(null);
      await loadWorkspaceData(auth.user);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleRegisterReader = async (e: FormEvent) => {
    e.preventDefault();
    const session = ++sessionRevision.current;
    try {
      const auth = await api.registerReader(authFullName, authEmail, authPassword);
      if (session !== sessionRevision.current) return;
      setStoredToken(auth.token);
      setCurrentUser(auth.user);
      clearAuthForm();
      showNotice(`Account created! Welcome, ${auth.user.fullName}.`);
      await loadWorkspaceData(auth.user);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const resetBookForm = () => {
    setEditingBookId(null);
    setEditingBookVersion(null);
    setBookTitle('');
    setBookAuthor('');
    setBookDescription('');
    setBookYear('');
  };

  const resetWorkspaceState = () => {
    sessionRevision.current++;
    returnInFlight.current = false;
    assistedInFlight.current.clear();
    assistedConflicts.current.clear();
    assistedWorkspaceReady.current.clear();
    historyVersions.current.clear();
    setAssistedLoanIds([]);
    setAssistedResolvedIds([]);
    setReturningLoan(null);
    setResolvedLoanIds([]);
    setStoredToken(null);
    setCurrentUser(null);
    setBooks([]);
    setUsers([]);
    setOverdue([]);
    setMyActiveLoans([]);
    setMyHistory([]);
    setMyReminders([]);
    setSelectedUser(null);
    setNewLibName('');
    setNewLibEmail('');
    setNewLibPassword('');
    resetBookForm();
    setBorrowingBook(null);
    setBorrowDays('14');
    setReminderTarget(null);
    setReminderMessage('');
    setSearchQuery('');
    setLibrarianTab('catalogue');
    setReaderTab('catalogue');
    setHistoryRefresh(0);
    requests.current = { books: 0, reader: 0, overdue: 0 };
    clearAuthForm();
    setAuthMode('login');
    setError(null);
    setNotice(null);
  };

  const handleLogout = () => {
    resetWorkspaceState();
  };

  const handleSearchSubmit = async (e: FormEvent) => {
    e.preventDefault();
    await loadBooks(searchQuery);
  };

  const handleBookSubmit = async (e: FormEvent) => {
    e.preventDefault();
    const session = sessionRevision.current;
    const payload = {
      title: bookTitle,
      author: bookAuthor,
      description: bookDescription || null,
      yearOfPublication: bookYear ? Number(bookYear) : null,
      version: editingBookId !== null ? editingBookVersion : null,
    };

    try {
      if (editingBookId !== null) {
        await api.updateBook(editingBookId, payload);
        if (session !== sessionRevision.current) return;
        showNotice(`Updated book #${editingBookId}.`);
      } else {
        const created = await api.createBook(payload);
        if (session !== sessionRevision.current) return;
        showNotice(`Added "${created.title}" to the catalogue.`);
      }
      resetBookForm();
      if (currentUser) await loadWorkspaceData(currentUser, searchQuery);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleDeleteBook = async (book: Book) => {
    const session = sessionRevision.current;
    try {
      await api.deleteBook(book.id);
      if (session !== sessionRevision.current) return;
      showNotice(`Deleted "${book.title}".`);
      if (currentUser) await loadWorkspaceData(currentUser, searchQuery);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleBorrowSubmit = async (e: FormEvent) => {
    e.preventDefault();
    if (!borrowingBook || !currentUser) return;
    const session = sessionRevision.current;
    try {
      const record = await api.borrowBook(borrowingBook.id, Number(borrowDays || '0'));
      if (session !== sessionRevision.current) return;
      showNotice(`Borrowed "${borrowingBook.title}" (due ${formatDate(record.dueDate)}).`);
      setBorrowingBook(null);
      await loadWorkspaceData(currentUser, searchQuery);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleReturnBook = async (loan: BorrowedBookRow) => {
    if (!currentUser || returnInFlight.current || resolvedLoanIds.includes(loan.id)) return;
    const session = sessionRevision.current;
    returnInFlight.current = true;
    setReturningLoan(loan.id);
    let conflict: ApiError | null = null;
    try {
      try {
        const res = await api.returnLoan(loan.id);
        if (session !== sessionRevision.current) return;
        showNotice(`${res.message}: "${loan.title}".`);
      } catch (err) {
        if (session !== sessionRevision.current) return;
        if (!(err instanceof ApiError) || err.status !== 409) {
          handleError(err);
          return;
        }
        conflict = err;
        handleError(err);
      }
      setResolvedLoanIds((ids) => [...ids, loan.id]);
      const bookVersion = ++requests.current.books;
      const readerVersion = ++requests.current.reader;
      const results = await Promise.allSettled([
        api.listBooks(searchQuery).then((list) => {
          if (session === sessionRevision.current && bookVersion === requests.current.books) setBooks(list);
        }),
        api.getMyBorrowedBooks().then((rows) => {
          if (session === sessionRevision.current && readerVersion === requests.current.reader) setMyActiveLoans(rows);
          return rows;
        }),
        api.getMyHistory().then((rows) => {
          if (session === sessionRevision.current && readerVersion === requests.current.reader) setMyHistory(rows);
        }),
      ]);
      if (session !== sessionRevision.current) return;
      if (conflict && results.every((result) => result.status === 'fulfilled') &&
          readerVersion === requests.current.reader && bookVersion === requests.current.books) {
        const activeResult = results[1];
        if (activeResult.status === 'fulfilled' && activeResult.value.some((row) => row.id === loan.id && !row.returnedAt)) {
          setResolvedLoanIds((ids) => ids.filter((id) => id !== loan.id));
        }
      }
      if (results.some((result) => result.status === 'rejected')) {
        if (conflict) {
          setError({ status: conflict.status, message: `${conflict.message} Some data could not be refreshed. Please reload the page.`, details: conflict.details });
        } else {
          setError({ message: 'Return recorded, but some data could not be refreshed. Please reload the page.', details: [] });
        }
      }
    } finally {
      if (session === sessionRevision.current) {
        returnInFlight.current = false;
        setReturningLoan(null);
      }
    }
  };

  const handleCreateLibrarian = async (e: FormEvent) => {
    e.preventDefault();
    if (!currentUser) return;
    const session = sessionRevision.current;
    try {
      const created = await api.createLibrarian(newLibName, newLibEmail, newLibPassword);
      if (session !== sessionRevision.current) return;
      setNewLibName('');
      setNewLibEmail('');
      setNewLibPassword('');
      showNotice(`Added librarian "${created.fullName}" (${created.email}).`);
      await loadWorkspaceData(currentUser, searchQuery);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleToggleActive = async (user: User) => {
    if (!currentUser) return;
    const session = sessionRevision.current;
    try {
      if (user.isActive) {
        await api.deactivateUser(user.id);
      } else {
        await api.activateUser(user.id);
      }
      if (session !== sessionRevision.current) return;
      showNotice(`${user.isActive ? 'Deactivated' : 'Activated'} ${user.fullName}.`);
      await loadWorkspaceData(currentUser, searchQuery);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleDeleteUser = async (user: User) => {
    if (!currentUser) return;
    const session = sessionRevision.current;
    try {
      await api.deleteUser(user.id);
      if (session !== sessionRevision.current) return;
      showNotice(`Deleted ${user.role.toLowerCase()} "${user.fullName}".`);
      if (selectedUser?.id === user.id) {
        setSelectedUser(null);
      }
      await loadWorkspaceData(currentUser, searchQuery);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const renderSession = sessionRevision.current;
  const beginAssistedReturn = (loanId: number) => {
    if (renderSession !== sessionRevision.current || assistedInFlight.current.has(loanId)) return false;
    assistedInFlight.current.add(loanId);
    setAssistedLoanIds([...assistedInFlight.current]);
    return true;
  };

  const endAssistedReturn = (loanId: number) => {
    if (renderSession !== sessionRevision.current) return;
    assistedInFlight.current.delete(loanId);
    setAssistedLoanIds([...assistedInFlight.current]);
  };

  const loadAssistedHistory = useCallback(async (userId: number) => {
    const session = sessionRevision.current;
    const version = (historyVersions.current.get(userId) ?? 0) + 1;
    historyVersions.current.set(userId, version);
    const rows = await api.getUserHistory(userId);
    if (session !== sessionRevision.current || historyVersions.current.get(userId) !== version) return null;
    const retryable = rows.filter((row) => !row.returnedAt && assistedConflicts.current.has(row.id) && assistedWorkspaceReady.current.has(row.id));
    if (retryable.length) {
      const ids = new Set(retryable.map((row) => row.id));
      ids.forEach((id) => { assistedConflicts.current.delete(id); assistedWorkspaceReady.current.delete(id); });
      setAssistedResolvedIds((existing) => existing.filter((id) => !ids.has(id)));
    }
    return rows;
  }, []);

  const refreshAfterAssistedReturn = async (loanId: number, userId: number, conflict: boolean, isMounted: () => boolean) => {
    const session = renderSession;
    if (session !== sessionRevision.current) return null;
    setAssistedResolvedIds((ids) => [...ids, loanId]);
    if (conflict) assistedConflicts.current.add(loanId);
    const bookVersion = ++requests.current.books;
    const overdueVersion = ++requests.current.overdue;
    const historyRequest = loadAssistedHistory(userId);
    const historyVersion = historyVersions.current.get(userId);
    const results = await Promise.allSettled([
      historyRequest,
      api.listBooks(searchQuery).then((list) => {
        if (session === sessionRevision.current && bookVersion === requests.current.books) setBooks(list);
      }),
      api.getOverdueBooks().then((rows) => {
        if (session === sessionRevision.current && overdueVersion === requests.current.overdue) setOverdue(rows);
      }),
    ]);
    if (session !== sessionRevision.current) return null;
    const history = results[0];
    const valid = results.every((result) => result.status === 'fulfilled') &&
      bookVersion === requests.current.books && overdueVersion === requests.current.overdue &&
      history.status === 'fulfilled' && history.value !== null && historyVersion === historyVersions.current.get(userId);
    if (valid && conflict && history.status === 'fulfilled' && history.value?.some((row) => row.id === loanId && !row.returnedAt)) {
      assistedConflicts.current.delete(loanId);
      setAssistedResolvedIds((ids) => ids.filter((id) => id !== loanId));
    }
    if (!valid && conflict && results[1].status === 'fulfilled' && results[2].status === 'fulfilled' &&
        bookVersion === requests.current.books && overdueVersion === requests.current.overdue) {
      assistedWorkspaceReady.current.add(loanId);
    }
    const failures = results.filter((result) => result.status === 'rejected');
    if (failures.length) {
      setError({ message: 'Some data could not be refreshed. Please reload the page.', details: failures.map((result) => result.reason instanceof Error ? result.reason.message : 'Unexpected error') });
    }
    if (!isMounted()) setHistoryRefresh((revision) => revision + 1);
    return history.status === 'fulfilled' ? history.value : null;
  };

  const handleSendReminder = async (e: FormEvent) => {
    e.preventDefault();
    if (!reminderTarget) return;
    const session = sessionRevision.current;
    try {
      await api.sendReminder(reminderTarget.userId, reminderMessage, reminderTarget.bookId);
      if (session !== sessionRevision.current) return;
      showNotice(`Reminder sent to ${reminderTarget.fullName}.`);
      setReminderTarget(null);
      setReminderMessage('');
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const handleMarkReminderRead = async (id: number) => {
    if (!currentUser) return;
    const session = sessionRevision.current;
    try {
      await api.markReminderRead(id);
      if (session !== sessionRevision.current) return;
      await loadWorkspaceData(currentUser, searchQuery);
    } catch (err) {
      if (session === sessionRevision.current) handleError(err);
    }
  };

  const unreadReminders = myReminders.filter((r) => !r.readAt);

  return (
    <div className="app">
      <header className="header">
        <div>
          <h1>SharpAndRusty Library</h1>
          <p className="subtitle">
            .NET Aspire + PostgreSQL + Esox.SharpAndRusty Reference Application
          </p>
        </div>
        <div className="header-actions">
          <span className={`pill ${apiHealthy ? 'pill-ok' : 'pill-warn'}`}>
            {apiHealthy === null
              ? 'Checking API...'
              : apiHealthy
                ? 'API Ready'
                : 'API Unreachable'}
          </span>
          <a
            className="btn btn-secondary"
            href={`${API_BASE_URL}/swagger`}
            target="_blank"
            rel="noreferrer"
          >
            Swagger UI ↗
          </a>
          {currentUser && (
            <>
              <span className="pill pill-role">
                {currentUser.fullName} ({currentUser.role})
              </span>
              <button className="btn btn-secondary" onClick={handleLogout}>
                Sign Out
              </button>
            </>
          )}
        </div>
      </header>

      {error && (
        <div className="banner banner-error" role="alert">
          <div>
            <strong>
              {error.status ? `HTTP ${error.status}: ` : ''}
              {error.message}
            </strong>
            {error.details.length > 0 && (
              <ul>
                {error.details.map((detail, idx) => (
                  <li key={idx}>{detail}</li>
                ))}
              </ul>
            )}
          </div>
          <button className="close-btn" onClick={() => setError(null)}>
            ×
          </button>
        </div>
      )}

      {notice && (
        <div className="banner banner-ok" role="status">
          <span>{notice}</span>
          <button className="close-btn" onClick={() => setNotice(null)}>
            ×
          </button>
        </div>
      )}

      {/* Initial boot loading */}
      {initialized === null && (
        <section className="card auth-card">
          <p className="muted">Connecting to the library backend...</p>
        </section>
      )}

      {/* First-start: Initial Librarian Sign-Up */}
      {initialized === false && !currentUser && (
        <section className="card auth-card">
          <h2>Initial Librarian Setup</h2>
          <p className="muted">
            No librarian exists yet. Create the first Librarian account to initialize
            the library. Passwords are stored as salted hashes.
          </p>
          <form onSubmit={handleInitialSetup} className="form">
            <label>
              Full Name
              <input
                value={authFullName}
                onChange={(e) => setAuthFullName(e.target.value)}
                placeholder="Ada Lovelace"
              />
            </label>
            <label>
              Email (Login)
              <input
                type="email"
                value={authEmail}
                onChange={(e) => setAuthEmail(e.target.value)}
                placeholder="librarian@library.local"
              />
            </label>
            <label>
              Password (min 6 characters)
              <input
                type="password"
                value={authPassword}
                onChange={(e) => setAuthPassword(e.target.value)}
                placeholder="••••••••"
              />
            </label>
            <label>
              Setup secret (required outside Development)
              <input
                type="password"
                value={setupSecret}
                onChange={(e) => setSetupSecret(e.target.value)}
                autoComplete="off"
              />
            </label>
            <button type="submit" className="btn btn-primary">
              Create Initial Librarian
            </button>
          </form>
        </section>
      )}

      {/* Login / Reader Registration */}
      {initialized === true && !currentUser && (
        <section className="card auth-card">
          <div className="tabs">
            <button
              className={`tab ${authMode === 'login' ? 'active' : ''}`}
              onClick={() => {
                setAuthMode('login');
                setError(null);
              }}
            >
              Sign In
            </button>
            <button
              className={`tab ${authMode === 'register' ? 'active' : ''}`}
              onClick={() => {
                setAuthMode('register');
                setError(null);
              }}
            >
              Reader Sign Up
            </button>
          </div>

          {authMode === 'login' ? (
            <form onSubmit={handleLogin} className="form">
              <label>
                Email
                <input
                  type="email"
                  value={authEmail}
                  onChange={(e) => setAuthEmail(e.target.value)}
                  placeholder="you@example.com"
                />
              </label>
              <label>
                Password
                <input
                  type="password"
                  value={authPassword}
                  onChange={(e) => setAuthPassword(e.target.value)}
                  placeholder="••••••••"
                />
              </label>
              <button type="submit" className="btn btn-primary">
                Sign In
              </button>
            </form>
          ) : (
            <form onSubmit={handleRegisterReader} className="form">
              <label>
                Full Name
                <input
                  value={authFullName}
                  onChange={(e) => setAuthFullName(e.target.value)}
                  placeholder="Grace Hopper"
                />
              </label>
              <label>
                Email
                <input
                  type="email"
                  value={authEmail}
                  onChange={(e) => setAuthEmail(e.target.value)}
                  placeholder="grace@example.com"
                />
              </label>
              <label>
                Password (min 6 characters)
                <input
                  type="password"
                  value={authPassword}
                  onChange={(e) => setAuthPassword(e.target.value)}
                  placeholder="••••••••"
                />
              </label>
              <button type="submit" className="btn btn-primary">
                Register as Reader
              </button>
            </form>
          )}
        </section>
      )}

      {/* LIBRARIAN WORKSPACE */}
      {currentUser?.role === 'Librarian' && (
        <>
          <nav className="tabs">
            <button
              className={`tab ${librarianTab === 'catalogue' ? 'active' : ''}`}
              onClick={() => setLibrarianTab('catalogue')}
            >
              Catalogue ({books.length})
            </button>
            <button
              className={`tab ${librarianTab === 'users' ? 'active' : ''}`}
              onClick={() => setLibrarianTab('users')}
            >
              Users &amp; Librarians ({users.length})
            </button>
            <button
              className={`tab ${librarianTab === 'overdue' ? 'active' : ''}`}
              onClick={() => setLibrarianTab('overdue')}
            >
              Overdue &amp; Reminders ({overdue.length})
            </button>
          </nav>

          {librarianTab === 'catalogue' && (
            <div className="grid">
              <section className="card">
                <h2>{editingBookId ? `Edit Book #${editingBookId}` : 'Add Book'}</h2>
                <form onSubmit={handleBookSubmit} className="form">
                  <label>
                    Title
                    <input
                      value={bookTitle}
                      onChange={(e) => setBookTitle(e.target.value)}
                      placeholder="e.g. Programming Rust"
                    />
                  </label>
                  <label>
                    Author
                    <input
                      value={bookAuthor}
                      onChange={(e) => setBookAuthor(e.target.value)}
                      placeholder="e.g. Jim Blandy"
                    />
                  </label>
                  <label>
                    Description (optional)
                    <textarea
                      rows={2}
                      value={bookDescription}
                      onChange={(e) => setBookDescription(e.target.value)}
                      placeholder="Short summary..."
                    />
                  </label>
                  <label>
                    Year of Publication (optional)
                    <input
                      type="number"
                      value={bookYear}
                      onChange={(e) => setBookYear(e.target.value)}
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
                        onClick={resetBookForm}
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
                  <form onSubmit={handleSearchSubmit} className="search-bar">
                    <input
                      value={searchQuery}
                      onChange={(e) => setSearchQuery(e.target.value)}
                      placeholder="Search title, author, description..."
                    />
                    <button type="submit" className="btn btn-secondary btn-sm">
                      Search
                    </button>
                    {searchQuery && (
                      <button
                        type="button"
                        className="btn btn-secondary btn-sm"
                        onClick={() => {
                          setSearchQuery('');
                          void loadBooks('');
                        }}
                      >
                        Clear
                      </button>
                    )}
                  </form>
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
                              onClick={() => {
                                setEditingBookId(book.id);
                                setEditingBookVersion(book.version);
                                setBookTitle(book.title);
                                setBookAuthor(book.author);
                                setBookDescription(book.description ?? '');
                                setBookYear(
                                  book.yearOfPublication
                                    ? String(book.yearOfPublication)
                                    : ''
                                );
                              }}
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
                              onClick={() => handleDeleteBook(book)}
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

          {librarianTab === 'users' && (
            <div className="grid">
              <section className="card">
                <h2>Add New Librarian</h2>
                <form onSubmit={handleCreateLibrarian} className="form">
                  <label>
                    Full Name
                    <input
                      value={newLibName}
                      onChange={(e) => setNewLibName(e.target.value)}
                      placeholder="New Librarian"
                    />
                  </label>
                  <label>
                    Email (Login)
                    <input
                      type="email"
                      value={newLibEmail}
                      onChange={(e) => setNewLibEmail(e.target.value)}
                      placeholder="librarian2@library.local"
                    />
                  </label>
                  <label>
                    Password (min 6 characters)
                    <input
                      type="password"
                      value={newLibPassword}
                      onChange={(e) => setNewLibPassword(e.target.value)}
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
                              onClick={() => setSelectedUser(user)}
                            >
                              Loan History
                            </button>
                            <button
                              className="btn btn-sm btn-secondary"
                              disabled={isSelf}
                              onClick={() => handleToggleActive(user)}
                            >
                              {user.isActive ? 'Deactivate' : 'Activate'}
                            </button>
                            <button
                              className="btn btn-sm btn-danger"
                              disabled={isSelf}
                              onClick={() => handleDeleteUser(user)}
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
                    onReturnRecorded={refreshAfterAssistedReturn}
                    loadHistory={loadAssistedHistory}
                    beginReturn={beginAssistedReturn}
                    endReturn={endAssistedReturn}
                    pendingLoanIds={[...assistedLoanIds, ...assistedResolvedIds]}
                    historyRefresh={historyRefresh}
                  />
                )}
              </section>
            </div>
          )}

          {librarianTab === 'overdue' && (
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
                            onClick={() => {
                              setReminderTarget(item);
                              setReminderMessage(
                                `Friendly reminder: "${item.title}" was due on ${formatDate(item.dueDate)}. Please return it soon.`
                              );
                            }}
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
        </>
      )}

      {/* READER WORKSPACE */}
      {currentUser?.role === 'Reader' && (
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
                        onClick={() => handleMarkReminderRead(r.id)}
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
              className={`tab ${readerTab === 'catalogue' ? 'active' : ''}`}
              onClick={() => setReaderTab('catalogue')}
            >
              Catalogue ({books.length})
            </button>
            <button
              className={`tab ${readerTab === 'loans' ? 'active' : ''}`}
              onClick={() => setReaderTab('loans')}
            >
              My Loans ({myActiveLoans.length})
            </button>
            <button
              className={`tab ${readerTab === 'reminders' ? 'active' : ''}`}
              onClick={() => setReaderTab('reminders')}
            >
              Reminders ({unreadReminders.length} unread)
            </button>
          </nav>

          {readerTab === 'catalogue' && (
            <section className="card">
              <div className="card-header">
                <h2>Library Catalogue</h2>
                <form onSubmit={handleSearchSubmit} className="search-bar">
                  <input
                    value={searchQuery}
                    onChange={(e) => setSearchQuery(e.target.value)}
                    placeholder="Search title, author, description..."
                  />
                  <button type="submit" className="btn btn-secondary btn-sm">
                    Search
                  </button>
                  {searchQuery && (
                    <button
                      type="button"
                      className="btn btn-secondary btn-sm"
                      onClick={() => {
                        setSearchQuery('');
                        void loadBooks('');
                      }}
                    >
                      Clear
                    </button>
                  )}
                </form>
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
                              onClick={() => {
                                setBorrowingBook(book);
                                setBorrowDays('14');
                              }}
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

          {readerTab === 'loans' && (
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
                            disabled={returningLoan !== null || resolvedLoanIds.includes(loan.id)}
                            onClick={() => void handleReturnBook(loan)}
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

          {readerTab === 'reminders' && (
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
                              onClick={() => handleMarkReminderRead(r.id)}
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
        </>
      )}

      {/* Borrow Book Modal (Reader) */}
      {borrowingBook && (
        <div className="modal-backdrop" onClick={() => setBorrowingBook(null)}>
          <div className="modal card" onClick={(e) => e.stopPropagation()}>
            <h2>Borrow &ldquo;{borrowingBook.title}&rdquo;</h2>
            <form onSubmit={handleBorrowSubmit} className="form">
              <label>
                Loan Duration (days, 0 = default 14)
                <input
                  type="number"
                  value={borrowDays}
                  onChange={(e) => setBorrowDays(e.target.value)}
                />
              </label>
              <div className="form-actions">
                <button type="submit" className="btn btn-primary">
                  Confirm Borrow
                </button>
                <button
                  type="button"
                  className="btn btn-secondary"
                  onClick={() => setBorrowingBook(null)}
                >
                  Cancel
                </button>
              </div>
            </form>
          </div>
        </div>
      )}

      {/* Send Reminder Modal (Librarian) */}
      {reminderTarget && (
        <div className="modal-backdrop" onClick={() => setReminderTarget(null)}>
          <div className="modal card" onClick={(e) => e.stopPropagation()}>
            <h2>Send Reminder to {reminderTarget.fullName}</h2>
            <p className="muted">
              Overdue book: <strong>{reminderTarget.title}</strong>
            </p>
            <form onSubmit={handleSendReminder} className="form">
              <label>
                Reminder Message
                <textarea
                  rows={3}
                  value={reminderMessage}
                  onChange={(e) => setReminderMessage(e.target.value)}
                />
              </label>
              <div className="form-actions">
                <button type="submit" className="btn btn-primary">
                  Send Reminder
                </button>
                <button
                  type="button"
                  className="btn btn-secondary"
                  onClick={() => setReminderTarget(null)}
                >
                  Cancel
                </button>
              </div>
            </form>
          </div>
        </div>
      )}
    </div>
  );
}
