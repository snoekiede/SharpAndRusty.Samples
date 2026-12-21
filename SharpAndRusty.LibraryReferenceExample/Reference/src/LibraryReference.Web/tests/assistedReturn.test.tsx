// @vitest-environment jsdom
import { StrictMode } from 'react';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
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

function setupApi(user: User, returnResponse?: () => Promise<Response>) {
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
    if (path === '/books/my-borrowed') return json([loan]);
    if (path === '/users/me/history') return json([loan]);
    if (path === '/reminders/my') return json([]);
    if (path === '/books/return') return json({ id: 7, bookId: 3, userId: 2, returnedByUserId: 2, message: 'Returned' });
    if (path === '/books/3/return-for/2' && init?.method === 'POST') {
      const response = returnResponse ? await returnResponse() : json({ id: 7, bookId: 3, userId: 2, returnedByUserId: 1, message: 'Returned' });
      if (response.ok) returned = true;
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
    const returnCall = fetchMock.mock.calls.find(([url]) => String(url).endsWith('/books/3/return-for/2'));
    expect(returnCall?.[1]?.method).toBe('POST');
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
    expect(alert.textContent).toContain('may already have been returned');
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
    expect(fetchMock.mock.calls.filter(([url]) => String(url).endsWith('/books/3/return-for/2'))).toHaveLength(1);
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
    await waitFor(() => expect(fetchMock.mock.calls.some(([url]) => String(url).endsWith('/books/return'))).toBe(true));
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
