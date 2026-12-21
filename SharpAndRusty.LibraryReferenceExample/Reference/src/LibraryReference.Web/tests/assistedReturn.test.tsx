// @vitest-environment jsdom
import { StrictMode } from 'react';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import App from '../src/App';
import { api } from '../src/api';
import type { User } from '../src/types';

const librarian: User = {
  id: 1, fullName: 'Alex Librarian', email: 'alex@example.com', role: 'Librarian',
  isActive: true, createdAt: '2026-01-01', updatedAt: '2026-01-01',
};
const reader: User = {
  id: 2, fullName: 'Sam Reader', email: 'sam@example.com', role: 'Reader',
  isActive: false, createdAt: '2026-01-01', updatedAt: '2026-01-01',
};
const loan = {
  id: 7, bookId: 3, userId: 2, title: 'The Sample Book', author: 'A. Author',
  borrowedAt: '2026-01-01', dueDate: '2026-01-15', returnedAt: null,
};
const book = {
  id: 3, title: loan.title, author: loan.author, available: false,
  createdAt: '2026-01-01', updatedAt: '2026-01-01', version: 1,
};

function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function setupApi(user: User, returnResponse?: () => Promise<Response>, conflictMeansReturned = true) {
  let returned = false;
  const fetchMock = vi.fn(async (input: string | URL | Request, init?: RequestInit): Promise<Response> => {
    const path = new URL(String(input)).pathname;
    if (path === '/health/ready') return json({});
    if (path === '/auth/status') return json({ initialized: true });
    if (path === '/auth/me') return json(user);
    if (path === '/users') return json([librarian, reader]);
    if (path === '/books') return json([{ ...book, available: returned }]);
    if (path === '/books/overdue') return json(returned ? [] : [{ ...loan, fullName: reader.fullName, email: reader.email }]);
    if (path === '/users/2/history') return json([{ ...loan, returnedAt: returned ? '2026-02-01' : null }]);
    if (path === '/users/1/history') return json([]);
    if (path === '/books/my-borrowed') return json(returned ? [] : [loan]);
    if (path === '/users/me/history') return json([{ ...loan, returnedAt: returned ? '2026-02-01' : null }]);
    if (path === '/reminders/my') return json([]);
    if (path === '/loans/7/return' && init?.method === 'POST') {
      const response = returnResponse ? await returnResponse() : json({ id: 7, bookId: 3, userId: 2, returnedByUserId: user.id, message: 'Returned' });
      if (response.ok || (response.status === 409 && conflictMeansReturned)) returned = true;
      return response;
    }
    throw new Error(`Unexpected request: ${path}`);
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

async function openReaderHistory() {
  fireEvent.click(await screen.findByRole('button', { name: /Users & Librarians/ }));
  const row = screen.getByText('Sam Reader').closest('tr');
  if (!row) throw new Error('Reader row not found');
  fireEvent.click(within(row).getByRole('button', { name: 'Loan History' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Record Return' }));
  return screen.getByRole('dialog', { name: 'Confirm Return' });
}

beforeEach(() => {
  localStorage.clear();
  localStorage.setItem('sharp_and_rusty_library_token', 'test-token');
  HTMLDialogElement.prototype.showModal = function () { this.setAttribute('open', ''); };
  HTMLDialogElement.prototype.close = function () { this.removeAttribute('open'); };
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('librarian-assisted returns', () => {
  it('records a return for a deactivated reader and refreshes all affected views', async () => {
    const fetchMock = setupApi(librarian);
    render(<StrictMode><App /></StrictMode>);
    const dialog = await openReaderHistory();
    expect(within(dialog).getByText('The Sample Book')).toBeTruthy();
    expect(within(dialog).getByText('Sam Reader')).toBeTruthy();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    expect(await screen.findByRole('status', { name: '' })).toBeTruthy();
    await screen.findByText('No outstanding loans.');
    expect(screen.getByText(/Return recorded for/).textContent).toContain('Sam Reader');
    const returnCall = fetchMock.mock.calls.find(([url]) => String(url).endsWith('/loans/7/return'));
    expect(returnCall?.[1]?.method).toBe('POST');
    expect(returnCall?.[1]?.body).toBeUndefined();
    expect((returnCall?.[1]?.headers as Record<string, string>).Authorization).toBe('Bearer test-token');
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/users/2/history')).length).toBeGreaterThanOrEqual(2);
    fireEvent.click(screen.getByRole('button', { name: /Catalogue/ }));
    await screen.findByText('Available');
    fireEvent.click(screen.getByRole('button', { name: /Overdue & Reminders/ }));
    await screen.findByText('No overdue books right now.');
  });

  it('shows ProblemDetails when another user has already returned the loan', async () => {
    const fetchMock = setupApi(librarian, async () => json({ title: 'Not Found', detail: 'No active borrow record found', errors: { loan: ['Already returned'] } }, 404));
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    const alert = await within(dialog).findByRole('alert');
    expect(alert.textContent).toContain('HTTP 404: No active borrow record found');
    expect(alert.textContent).toContain('loan: Already returned');
    expect(alert.textContent).toContain('loan may have changed');
    expect(within(dialog).getByRole('button', { name: 'Confirm Return' }).hasAttribute('disabled')).toBe(false);
    expect(screen.queryByText(/Return recorded for/)).toBeNull();
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/users/2/history'))).toHaveLength(1);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    fireEvent.click(screen.getByRole('button', { name: 'Refresh History' }));
    await waitFor(() => expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/users/2/history'))).toHaveLength(2));
  });

  it('prevents duplicate submissions while the request is pending', async () => {
    let resolveReturn: (response: Response) => void = () => { throw new Error('not initialized'); };
    const pending = new Promise<Response>((resolve) => { resolveReturn = resolve; });
    const fetchMock = setupApi(librarian, () => pending);
    render(<App />);
    const dialog = await openReaderHistory();
    const confirm = within(dialog).getByRole('button', { name: 'Confirm Return' });
    fireEvent.click(confirm);
    fireEvent.click(confirm);
    expect(confirm.hasAttribute('disabled')).toBe(true);
    expect(within(dialog).getByRole('button', { name: 'Cancel' }).hasAttribute('disabled')).toBe(true);
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/loans/7/return'))).toHaveLength(1);
    resolveReturn(json({ id: 7, bookId: 3, userId: 2, returnedByUserId: 1, message: 'Returned' }));
    await screen.findByText('No outstanding loans.');
  });

  it('hides librarian actions from readers while preserving reader self-return', async () => {
    const fetchMock = setupApi({ ...reader, isActive: true });
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: /My Loans/ }));
    expect(screen.queryByRole('button', { name: 'Record Return' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Users & Librarians/ })).toBeNull();
    fireEvent.click(await screen.findByRole('button', { name: 'Return' }));
    await waitFor(() => expect(fetchMock.mock.calls.some(([url]) => String(url).endsWith('/loans/7/return'))).toBe(true));
  });


  it('refreshes history, catalogue and overdue after a conflict', async () => {
    const fetchMock = setupApi(librarian, async () => json({ detail: 'Already returned' }, 409));
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    expect((await screen.findByRole('alert')).textContent).toContain('HTTP 409: Already returned');
    await screen.findByText('No outstanding loans.');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/users/2/history'))).toHaveLength(2);
    fireEvent.click(screen.getByRole('button', { name: /Catalogue/ }));
    await screen.findByText('Available');
    fireEvent.click(screen.getByRole('button', { name: /Overdue & Reminders/ }));
    await screen.findByText('No overdue books right now.');
  });

  it.each([200, 409])('refreshes reader views after return status %i and blocks duplicate submissions', async (status) => {
    let resolveReturn: (response: Response) => void = () => { throw new Error('not initialized'); };
    const pending = new Promise<Response>((resolve) => { resolveReturn = resolve; });
    const fetchMock = setupApi({ ...reader, isActive: true }, () => pending);
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: /My Loans/ }));
    const button = await screen.findByRole('button', { name: 'Return' });
    fireEvent.click(button);
    fireEvent.click(button);
    expect(button.hasAttribute('disabled')).toBe(true);
    const calls = fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/loans/7/return'));
    expect(calls).toHaveLength(1);
    expect(calls[0][1]?.body).toBeUndefined();
    resolveReturn(status === 200 ? json({ message: 'Returned' }) : json({ detail: 'Already returned' }, 409));
    await screen.findByText('You have no active loans.');
    if (status === 409) expect((await screen.findByRole('alert')).textContent).toContain('Already returned');
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/users/me/history'))).toHaveLength(2);
    fireEvent.click(screen.getByRole('button', { name: /Catalogue/ }));
    await screen.findByText('Available');
  });

  it('does not replace another user’s history when an earlier return finishes', async () => {
    let resolveReturn: (response: Response) => void = () => { throw new Error('not initialized'); };
    const pending = new Promise<Response>((resolve) => { resolveReturn = resolve; });
    setupApi(librarian, () => pending);
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    const row = screen.getByText('Alex Librarian (You)').closest('tr');
    if (!row) throw new Error('Librarian row not found');
    fireEvent.click(within(row).getByRole('button', { name: 'Loan History' }));
    await screen.findByText('No loan history for this user.');
    resolveReturn(json({ message: 'Returned' }));
    await waitFor(() => expect(screen.getByText('Loan History for Alex Librarian')).toBeTruthy());
    expect(screen.queryByText(/Return recorded for/)).toBeNull();
    expect(screen.getByText('No loan history for this user.')).toBeTruthy();
  });


  it('keeps a pending return locked after leaving and reopening the same history', async () => {
    let resolveReturn: (response: Response) => void = () => { throw new Error('not initialized'); };
    const pending = new Promise<Response>((resolve) => { resolveReturn = resolve; });
    const fetchMock = setupApi(librarian, () => pending);
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    fireEvent.click(screen.getByRole('button', { name: /Catalogue/ }));
    fireEvent.click(screen.getByRole('button', { name: /Users & Librarians/ }));
    const row = screen.getByText('Sam Reader').closest('tr');
    if (!row) throw new Error('Reader row not found');
    const button = await screen.findByRole('button', { name: 'Record Return' });
    expect(button.hasAttribute('disabled')).toBe(true);
    fireEvent.click(button);
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/loans/7/return'))).toHaveLength(1);
    resolveReturn(json({ message: 'Returned' }));
    await screen.findByText('No outstanding loans.');
  });

  it('ignores a return response after sign out', async () => {
    let resolveReturn: (response: Response) => void = () => { throw new Error('not initialized'); };
    const pending = new Promise<Response>((resolve) => { resolveReturn = resolve; });
    const fetchMock = setupApi({ ...reader, isActive: true }, () => pending);
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: /My Loans/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Return' }));
    fireEvent.click(screen.getByRole('button', { name: 'Sign Out' }));
    await screen.findByRole('button', { name: 'Reader Sign Up' });
    const count = fetchMock.mock.calls.length;
    await act(async () => { resolveReturn(json({ message: 'Returned' })); await pending; });
    expect(fetchMock.mock.calls.length).toBe(count);
    expect(screen.queryByText(/Returned:/)).toBeNull();
  });


  it('ignores a history response superseded by a newer refresh', async () => {
    setupApi(librarian);
    let resolveHistory: (rows: (typeof loan)[]) => void = () => { throw new Error('not initialized'); };
    const pending = new Promise<(typeof loan)[]>((resolve) => { resolveHistory = resolve; });
    vi.spyOn(api, 'getUserHistory').mockReturnValueOnce(pending).mockResolvedValueOnce([]);
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: /Users & Librarians/ }));
    const row = screen.getByText('Sam Reader').closest('tr');
    if (!row) throw new Error('Reader row not found');
    fireEvent.click(within(row).getByRole('button', { name: 'Loan History' }));
    fireEvent.click(screen.getByRole('button', { name: 'Refresh History' }));
    await screen.findByText('No loan history for this user.');
    await act(async () => { resolveHistory([loan]); await pending; });
    expect(screen.getByText('No loan history for this user.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Record Return' })).toBeNull();
  });


  it('allows the reader to retry a conflict when the refreshed loan is still active', async () => {
    const response = vi.fn().mockResolvedValueOnce(json({ detail: 'Book changed' }, 409))
      .mockResolvedValueOnce(json({ message: 'Returned' }));
    const fetchMock = setupApi({ ...reader, isActive: true }, response, false);
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: /My Loans/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Return' }));
    expect((await screen.findByRole('alert')).textContent).toContain('Book changed');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Return' }).hasAttribute('disabled')).toBe(false));
    fireEvent.click(screen.getByRole('button', { name: 'Return' }));
    await screen.findByText('You have no active loans.');
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/loans/7/return'))).toHaveLength(2);
  });

  it('allows the librarian to retry a conflict when refreshed history is still active', async () => {
    const response = vi.fn().mockResolvedValueOnce(json({ detail: 'Association changed' }, 409))
      .mockResolvedValueOnce(json({ message: 'Returned' }));
    const fetchMock = setupApi(librarian, response, false);
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    expect((await screen.findByRole('alert')).textContent).toContain('Association changed');
    await waitFor(() => expect(screen.getByRole('button', { name: 'Record Return' }).hasAttribute('disabled')).toBe(false));
    fireEvent.click(screen.getByRole('button', { name: 'Record Return' }));
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Confirm Return' }));
    await screen.findByText('No outstanding loans.');
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/loans/7/return'))).toHaveLength(2);
  });

  it('keeps the reader return blocked if the active-loans refresh fails', async () => {
    setupApi({ ...reader, isActive: true }, async () => json({ detail: 'Book changed' }, 409), false);
    vi.spyOn(api, 'getMyBorrowedBooks').mockResolvedValueOnce([loan]).mockRejectedValueOnce(new Error('Loans unavailable'));
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: /My Loans/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Return' }));
    await waitFor(() => expect(screen.getByRole('alert').textContent).toContain('could not be refreshed'));
    expect(screen.getByRole('button', { name: 'Return' }).hasAttribute('disabled')).toBe(true);
  });

  it('keeps the librarian return blocked if the history refresh fails', async () => {
    setupApi(librarian, async () => json({ detail: 'Book changed' }, 409), false);
    vi.spyOn(api, 'getUserHistory').mockResolvedValueOnce([loan]).mockRejectedValueOnce(new Error('History unavailable'));
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    await waitFor(() => expect(screen.getAllByRole('alert').some((alert) => alert.textContent?.includes('History unavailable'))).toBe(true));
    expect(screen.getByRole('button', { name: 'Record Return' }).hasAttribute('disabled')).toBe(true);
  });

  it.each(['listBooks', 'getOverdueBooks'] as const)('reports %s refresh failure after history unmounts', async (method) => {
    let rejectRefresh: (error: Error) => void = () => { throw new Error('not initialized'); };
    const pending = new Promise<never>((_, reject) => { rejectRefresh = reject; });
    setupApi(librarian);
    const spy = method === 'listBooks'
      ? vi.spyOn(api, 'listBooks').mockResolvedValueOnce([book]).mockReturnValueOnce(pending)
      : vi.spyOn(api, 'getOverdueBooks').mockResolvedValueOnce([]).mockReturnValueOnce(pending);
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    await waitFor(() => expect(spy).toHaveBeenCalledTimes(2));
    fireEvent.click(screen.getByRole('button', { name: /Catalogue/ }));
    await act(async () => { rejectRefresh(new Error('Refresh unavailable')); await pending.catch(() => {}); });
    expect((await screen.findByRole('alert')).textContent).toContain('Refresh unavailable');
  });

  it('keeps an active conflict blocked if the catalogue refresh fails', async () => {
    setupApi(librarian, async () => json({ detail: 'Book changed' }, 409), false);
    vi.spyOn(api, 'listBooks').mockResolvedValueOnce([book]).mockRejectedValueOnce(new Error('Catalogue unavailable'));
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    await waitFor(() => expect(screen.getAllByRole('alert').some((alert) => alert.textContent?.includes('Catalogue unavailable'))).toBe(true));
    expect(screen.getByRole('button', { name: 'Record Return' }).hasAttribute('disabled')).toBe(true);
  });


  it('does not unlock a conflict from superseded history; a fresh history can unlock it', async () => {
    setupApi(librarian, async () => json({ detail: 'Book changed' }, 409), false);
    let resolveStale: (rows: (typeof loan)[]) => void = () => { throw new Error('not initialized'); };
    let resolveFresh: (rows: (typeof loan)[]) => void = () => { throw new Error('not initialized'); };
    const stale = new Promise<(typeof loan)[]>((resolve) => { resolveStale = resolve; });
    const fresh = new Promise<(typeof loan)[]>((resolve) => { resolveFresh = resolve; });
    const history = vi.spyOn(api, 'getUserHistory')
      .mockResolvedValueOnce([loan]).mockReturnValueOnce(stale)
      .mockResolvedValueOnce([loan]).mockReturnValueOnce(fresh);
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    await waitFor(() => expect(history).toHaveBeenCalledTimes(2));
    fireEvent.click(screen.getByRole('button', { name: /Catalogue/ }));
    fireEvent.click(screen.getByRole('button', { name: /Users & Librarians/ }));
    await waitFor(() => expect(history).toHaveBeenCalledTimes(3));
    expect((await screen.findByRole('button', { name: 'Record Return' })).hasAttribute('disabled')).toBe(true);
    await act(async () => { resolveStale([loan]); await stale; });
    await waitFor(() => expect(history).toHaveBeenCalledTimes(4));
    expect(screen.queryByRole('button', { name: 'Record Return' })).toBeNull();
    await act(async () => { resolveFresh([loan]); await fresh; });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Record Return' }).hasAttribute('disabled')).toBe(false));
  });

  it('does not expose librarian actions without a session', async () => {
    setupApi(librarian);
    localStorage.clear();
    render(<App />);
    await screen.findByRole('button', { name: 'Reader Sign Up' });
    expect(screen.queryByRole('button', { name: 'Record Return' })).toBeNull();
    expect(screen.queryByRole('button', { name: /Users & Librarians/ })).toBeNull();
  });

  it('keeps the return successful but reports refresh failures', async () => {
    setupApi(librarian);
    const getHistory = vi.spyOn(api, 'getUserHistory');
    getHistory.mockImplementationOnce(async () => [loan]).mockRejectedValueOnce(new Error('History unavailable'));
    render(<App />);
    const dialog = await openReaderHistory();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm Return' }));
    expect((await screen.findByRole('alert')).textContent).toContain('History unavailable');
    expect(screen.getByText(/Return recorded for/)).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Record Return' }).hasAttribute('disabled')).toBe(true);
  });
});
