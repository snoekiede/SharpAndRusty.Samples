import { useEffect, useRef, useState } from 'react';
import { api, ApiError } from './api';
import { formatDate } from './formatDate';
import type { BorrowedBookRow, User } from './types';

interface Props {
  user: User;
  currentUser: User | null;
  onReturnRecorded: (loanId: number, userId: number, conflict: boolean, isMounted: () => boolean) => Promise<BorrowedBookRow[] | null>;
  loadHistory: (userId: number) => Promise<BorrowedBookRow[] | null>;
  beginReturn: (loanId: number) => boolean;
  endReturn: (loanId: number) => void;
  pendingLoanIds: number[];
  historyRefresh: number;
}

function describeError(error: unknown): string {
  if (error instanceof ApiError) {
    const details = error.details.length ? ` ${error.details.join(' ')}` : '';
    return `HTTP ${error.status}: ${error.message}${details}`;
  }
  return error instanceof Error ? error.message : 'Unexpected error';
}

export function UserLoanHistory({ user, currentUser, onReturnRecorded, loadHistory, beginReturn, endReturn, pendingLoanIds, historyRefresh }: Props) {
  const [history, setHistory] = useState<BorrowedBookRow[] | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [returnError, setReturnError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [selectedLoan, setSelectedLoan] = useState<BorrowedBookRow | null>(null);
  const [historyRevision, setHistoryRevision] = useState(0);
  const [submitting, setSubmitting] = useState(false);
  const submittingRef = useRef(false);
  const dialogRef = useRef<HTMLDialogElement>(null);
  const mounted = useRef(false);
  const historyRequest = useRef(0);
  const canRecordReturn = currentUser?.role === 'Librarian' && user.role === 'Reader';

  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  useEffect(() => {
    let cancelled = false;
    let settled = false;
    const request = ++historyRequest.current;
    loadHistory(user.id).then(
      (rows) => {
        settled = true;
        if (!cancelled && rows && mounted.current && request === historyRequest.current) {
          setHistory(rows);
          setLoadError(null);
        }
      },
      (error: unknown) => {
        settled = true;
        if (!cancelled && mounted.current && request === historyRequest.current) {
          setLoadError(describeError(error));
        }
      },
    );
    queueMicrotask(() => {
      if (!cancelled && !settled && mounted.current && request === historyRequest.current) {
        setHistory(null);
        setLoadError(null);
      }
    });
    return () => {
      cancelled = true;
    };
  }, [user.id, historyRevision, historyRefresh, loadHistory]);

  useEffect(() => {
    if (selectedLoan) dialogRef.current?.showModal();
  }, [selectedLoan]);

  const closeDialog = () => {
    dialogRef.current?.close();
    setSelectedLoan(null);
  };

  const recordReturn = async () => {
    if (!selectedLoan || !canRecordReturn || submittingRef.current || !beginReturn(selectedLoan.id)) return;
    const loan = selectedLoan;
    submittingRef.current = true;
    setSubmitting(true);
    setReturnError(null);
    setNotice(null);
    let conflict: ApiError | null = null;
    try {
      try {
        await api.returnLoan(loan.id);
      } catch (error) {
        if (!(error instanceof ApiError) || error.status !== 409) {
          if (mounted.current) {
            const changed = error instanceof ApiError && error.status === 404
              ? ' The loan may have changed; refresh the history to check.' : '';
            setReturnError(`${describeError(error)}${changed}`);
          }
          return;
        }
        conflict = error;
      }

      if (mounted.current) {
        if (conflict) {
          setLoadError(`${describeError(conflict)} Please check the refreshed loan history.`);
        } else {
          setNotice(`Return recorded for "${loan.title}" on behalf of ${user.fullName}.`);
          setLoadError(null);
        }
        closeDialog();
      }
      const request = ++historyRequest.current;
      const rows = await onReturnRecorded(loan.id, user.id, conflict !== null, () => mounted.current);
      if (rows && mounted.current && request === historyRequest.current) setHistory(rows);
    } finally {
      endReturn(loan.id);
      submittingRef.current = false;
      if (mounted.current) setSubmitting(false);
    }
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
                              disabled={submitting || pendingLoanIds.includes(row.id)}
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
