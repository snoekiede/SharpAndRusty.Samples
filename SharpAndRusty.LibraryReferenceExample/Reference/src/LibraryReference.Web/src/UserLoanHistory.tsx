import { useEffect, useRef, useState } from 'react';
import { api, ApiError } from './api';
import { formatDate } from './formatDate';
import type { BorrowedBookRow, User } from './types';

interface Props {
  user: User;
  currentUser: User | null;
  onReturnRecorded: () => Promise<void>;
}

function describeError(error: unknown): string {
  if (error instanceof ApiError) {
    const details = error.details.length ? ` ${error.details.join(' ')}` : '';
    return `HTTP ${error.status}: ${error.message}${details}`;
  }
  return error instanceof Error ? error.message : 'Unexpected error';
}

export function UserLoanHistory({ user, currentUser, onReturnRecorded }: Props) {
  const [history, setHistory] = useState<BorrowedBookRow[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [returnError, setReturnError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [selectedLoan, setSelectedLoan] = useState<BorrowedBookRow | null>(null);
  const [recordedIds, setRecordedIds] = useState<number[]>([]);
  const [historyRevision, setHistoryRevision] = useState(0);
  const [submitting, setSubmitting] = useState(false);
  const submittingRef = useRef(false);
  const dialogRef = useRef<HTMLDialogElement>(null);
  const canRecordReturn = currentUser?.role === 'Librarian' && user.role === 'Reader';

  useEffect(() => {
    let active = true;
    setHistory(null);
    setLoadError(null);
    api.getUserHistory(user.id).then(
      (rows) => { if (active) setHistory(rows); },
      (error: unknown) => { if (active) setLoadError(describeError(error)); },
    );
    return () => { active = false; };
  }, [user.id, historyRevision]);

  useEffect(() => {
    if (selectedLoan) dialogRef.current?.showModal();
  }, [selectedLoan]);

  const closeDialog = () => {
    dialogRef.current?.close();
    setSelectedLoan(null);
  };

  const recordReturn = async () => {
    if (!selectedLoan || !canRecordReturn || submittingRef.current) return;
    submittingRef.current = true;
    setSubmitting(true);
    setReturnError(null);
    setNotice(null);
    try {
      await api.returnBookOnBehalf(selectedLoan.bookId, user.id);
    } catch (error) {
      const changed = error instanceof ApiError && (error.status === 404 || error.status === 409)
        ? ' The loan may already have been returned; refresh the history to check.'
        : '';
      setReturnError(`${describeError(error)}${changed}`);
      submittingRef.current = false;
      setSubmitting(false);
      return;
    }

    setRecordedIds((ids) => [...ids, selectedLoan.id]);
    setNotice(`Return recorded for "${selectedLoan.title}" on behalf of ${user.fullName}.`);
    closeDialog();
    setLoadError(null);
    const results = await Promise.allSettled([
      api.getUserHistory(user.id).then(setHistory),
      onReturnRecorded(),
    ]);
    const failures = results.filter((result) => result.status === 'rejected');
    if (failures.length > 0) {
      setLoadError(`Return recorded, but some data could not be refreshed. ${failures.map((result) => describeError(result.reason)).join(' ')}`);
    }
    submittingRef.current = false;
    setSubmitting(false);
  };

  const outstanding = history?.filter((row) => !row.returnedAt) ?? [];

  return (
    <div className="subpanel">
      <h3>Loan History for {user.fullName}</h3>
      <button className="btn btn-sm btn-secondary" disabled={submitting} onClick={() => setHistoryRevision((revision) => revision + 1)}>
        Refresh History
      </button>
      {notice && <div className="banner banner-ok" role="status">{notice}</div>}
      {loadError && <div className="banner banner-error" role="alert">{loadError}</div>}
      {!history && !loadError && <p className="muted">Loading loan history...</p>}
      {history && (
        <>
          {user.role === 'Reader' && (
            <>
              <h3>Outstanding Loans</h3>
              {outstanding.length === 0 ? (
                <p className="muted">No outstanding loans.</p>
              ) : (
                <table className="table">
                  <thead><tr><th>Book</th><th>Borrowed</th><th>Due</th>{canRecordReturn && <th>Action</th>}</tr></thead>
                  <tbody>
                    {outstanding.map((row) => (
                      <tr key={row.id}>
                        <td><strong>{row.title}</strong><div className="muted">{row.author}</div></td>
                        <td>{formatDate(row.borrowedAt)}</td>
                        <td>{formatDate(row.dueDate)}</td>
                        {canRecordReturn && (
                          <td>
                            <button
                              className="btn btn-sm btn-primary"
                              disabled={submitting || recordedIds.includes(row.id)}
                              onClick={() => { setReturnError(null); setSelectedLoan(row); }}
                            >
                              Record Return
                            </button>
                          </td>
                        )}
                      </tr>
                    ))}
                  </tbody>
                </table>
              )}
            </>
          )}
          {history.length === 0 ? (
            <p className="muted">No loan history for this user.</p>
          ) : (
            <table className="table">
              <thead><tr><th>Book</th><th>Borrowed</th><th>Due</th><th>Returned</th></tr></thead>
              <tbody>
                {history.map((row) => (
                  <tr key={row.id}>
                    <td><strong>{row.title}</strong><div className="muted">{row.author}</div></td>
                    <td>{formatDate(row.borrowedAt)}</td>
                    <td>{formatDate(row.dueDate)}</td>
                    <td>{row.returnedAt ? formatDate(row.returnedAt) : <span className="pill pill-warn">Active</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </>
      )}
      {selectedLoan && canRecordReturn && (
        <dialog
          ref={dialogRef}
          className="modal card return-dialog"
          aria-labelledby="return-dialog-title"
          aria-describedby="return-dialog-description"
          onCancel={(event) => {
            event.preventDefault();
            if (!submitting) closeDialog();
          }}
        >
          <h2 id="return-dialog-title">Confirm Return</h2>
          <p id="return-dialog-description">Record the return of <strong>{selectedLoan.title}</strong> for <strong>{user.fullName}</strong>?</p>
          {returnError && <div className="banner banner-error" role="alert">{returnError}</div>}
          <div className="form-actions">
            <button type="button" className="btn btn-primary" disabled={submitting} onClick={() => void recordReturn()}>
              {submitting ? 'Recording...' : 'Confirm Return'}
            </button>
            <button type="button" className="btn btn-secondary" disabled={submitting} onClick={closeDialog} autoFocus>
              Cancel
            </button>
          </div>
        </dialog>
      )}
    </div>
  );
}
