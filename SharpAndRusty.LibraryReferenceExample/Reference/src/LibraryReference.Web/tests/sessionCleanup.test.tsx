// @vitest-environment jsdom
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import App from '../src/App';
import { api } from '../src/api';
import type { Book, User } from '../src/types';

const first: User = {
  id: 1, fullName: 'First Librarian', email: 'first@example.com', role: 'Librarian',
  isActive: true, createdAt: '2026-01-01', updatedAt: '2026-01-01',
};
const second: User = { ...first, id: 2, fullName: 'Second Librarian', email: 'second@example.com' };
const book: Book = {
  id: 3, title: 'Existing Book', author: 'An Author', description: 'Description',
  yearOfPublication: 2020, available: true, version: 5,
  createdAt: '2026-01-01', updatedAt: '2026-01-01',
};

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: Error) => void;
  const promise = new Promise<T>((res, rej) => { resolve = res; reject = rej; });
  return { promise, resolve, reject };
}

function setup() {
  vi.spyOn(api, 'checkReady').mockResolvedValue(true);
  vi.spyOn(api, 'getAuthStatus').mockResolvedValue({ initialized: true });
  vi.spyOn(api, 'getMe').mockResolvedValue(first);
  vi.spyOn(api, 'login').mockResolvedValue({ token: 'second-token', user: second });
  vi.spyOn(api, 'listBooks').mockResolvedValue([book]);
  vi.spyOn(api, 'listUsers').mockResolvedValue([first, second]);
  vi.spyOn(api, 'getOverdueBooks').mockResolvedValue([]);
  vi.spyOn(api, 'getUserHistory').mockResolvedValue([]);
  localStorage.setItem('sharp_and_rusty_library_token', 'first-token');
}

async function signInAsSecond() {
  fireEvent.change(await screen.findByLabelText('Email'), { target: { value: second.email } });
  fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'second-password' } });
  const form = screen.getByLabelText('Email').closest('form');
  if (!form) throw new Error('Login form not found');
  fireEvent.submit(form);
  await screen.findByText('Second Librarian (Librarian)');
}

function setBookForm(title: string) {
  fireEvent.change(screen.getByLabelText('Title'), { target: { value: title } });
  fireEvent.change(screen.getByLabelText('Author'), { target: { value: 'Draft Author' } });
  fireEvent.change(screen.getByLabelText('Description (optional)'), { target: { value: 'Draft description' } });
  fireEvent.change(screen.getByLabelText('Year of Publication (optional)'), { target: { value: '2024' } });
}

function expectBookFormEmpty() {
  for (const label of ['Title', 'Author', 'Description (optional)', 'Year of Publication (optional)']) {
    expect((screen.getByLabelText(label) as HTMLInputElement).value).toBe('');
  }
}

beforeEach(setup);
afterEach(() => {
  cleanup();
  localStorage.clear();
  vi.restoreAllMocks();
});

describe('workspace session cleanup', () => {
  it('clears librarian credentials, selections, search and edit state before another librarian signs in', async () => {
    render(<App />);
    await screen.findByText('Existing Book');
    fireEvent.click(screen.getByRole('button', { name: 'Edit' }));
    setBookForm('Private draft');
    fireEvent.change(screen.getByPlaceholderText('Search title, author, description...'), { target: { value: 'private search' } });
    fireEvent.click(screen.getByRole('button', { name: /Users & Librarians/ }));
    fireEvent.change(screen.getByLabelText('Full Name'), { target: { value: 'Private Name' } });
    fireEvent.change(screen.getByLabelText('Email (Login)'), { target: { value: 'private@example.com' } });
    fireEvent.change(screen.getByLabelText('Password (min 6 characters)'), { target: { value: 'private-password' } });
    const row = screen.getByText('Second Librarian').closest('tr');
    if (!row) throw new Error('User row not found');
    fireEvent.click(within(row).getByRole('button', { name: 'Loan History' }));
    await screen.findByText('No loan history for this user.');
    fireEvent.click(screen.getByRole('button', { name: 'Sign Out' }));
    expect((screen.getByLabelText('Email') as HTMLInputElement).value).toBe('');
    expect((screen.getByLabelText('Password') as HTMLInputElement).value).toBe('');
    await signInAsSecond();
    expect(screen.getByRole('heading', { name: 'Add Book' })).toBeTruthy();
    expectBookFormEmpty();
    expect((screen.getByPlaceholderText('Search title, author, description...') as HTMLInputElement).value).toBe('');
    fireEvent.click(screen.getByRole('button', { name: /Users & Librarians/ }));
    for (const label of ['Full Name', 'Email (Login)', 'Password (min 6 characters)']) {
      expect((screen.getByLabelText(label) as HTMLInputElement).value).toBe('');
    }
    expect(screen.queryByText('No loan history for this user.')).toBeNull();
  });

  it('resets every book field after creation and cancellation, and creates rather than updating after logout', async () => {
    const create = vi.spyOn(api, 'createBook').mockResolvedValue(book);
    const update = vi.spyOn(api, 'updateBook').mockResolvedValue(book);
    render(<App />);
    await screen.findByText('Existing Book');
    setBookForm('New book');
    fireEvent.click(screen.getByRole('button', { name: 'Add Book' }));
    await waitFor(() => expect(create).toHaveBeenCalledTimes(1));
    await waitFor(expectBookFormEmpty);
    fireEvent.click(screen.getByRole('button', { name: 'Edit' }));
    setBookForm('Edited draft');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expectBookFormEmpty();
    fireEvent.click(screen.getByRole('button', { name: 'Edit' }));
    fireEvent.click(screen.getByRole('button', { name: 'Sign Out' }));
    await signInAsSecond();
    await screen.findByText('Existing Book');
    expectBookFormEmpty();
    setBookForm('Another book');
    fireEvent.click(screen.getByRole('button', { name: 'Add Book' }));
    await waitFor(() => expect(create).toHaveBeenCalledTimes(2));
    expect(create.mock.calls[1][0].version).toBeNull();
    expect(update).not.toHaveBeenCalled();
  });

  it.each(['resolve', 'reject'] as const)('ignores a previous session mutation that later %ss', async (outcome) => {
    const pending = deferred<Book>();
    vi.spyOn(api, 'createBook').mockReturnValueOnce(pending.promise);
    const listBooks = vi.mocked(api.listBooks);
    render(<App />);
    await screen.findByText('Existing Book');
    setBookForm('Old submission');
    fireEvent.click(screen.getByRole('button', { name: 'Add Book' }));
    fireEvent.click(screen.getByRole('button', { name: 'Sign Out' }));
    await signInAsSecond();
    await waitFor(() => expect(listBooks).toHaveBeenCalledTimes(2));
    setBookForm('New session draft');
    await act(async () => {
      if (outcome === 'resolve') pending.resolve(book);
      else pending.reject(new Error('Old session failure'));
      await pending.promise.catch(() => undefined);
    });
    expect((screen.getByLabelText('Title') as HTMLInputElement).value).toBe('New session draft');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByRole('status')).toBeNull();
    expect(listBooks).toHaveBeenCalledTimes(2);
    expect(localStorage.getItem('sharp_and_rusty_library_token')).toBe('second-token');
  });

  it.each(['resolve', 'reject'] as const)('does not let a delayed restored session that %ss replace a new login', async (outcome) => {
    const pending = deferred<User>();
    vi.mocked(api.getMe).mockReturnValueOnce(pending.promise);
    render(<App />);
    await waitFor(() => expect(api.getMe).toHaveBeenCalled());
    await signInAsSecond();
    await act(async () => {
      if (outcome === 'resolve') pending.resolve(first);
      else pending.reject(new Error('Old token failed'));
      await pending.promise.catch(() => undefined);
    });
    expect(screen.getByText('Second Librarian (Librarian)')).toBeTruthy();
    expect(screen.queryByText('First Librarian (Librarian)')).toBeNull();
    expect(localStorage.getItem('sharp_and_rusty_library_token')).toBe('second-token');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(api.listBooks).toHaveBeenCalledTimes(1);
  });

  it('ignores an old catalogue response after signing in again', async () => {
    const pending = deferred<Book[]>();
    vi.mocked(api.listBooks).mockReturnValueOnce(pending.promise).mockResolvedValueOnce([book]);
    render(<App />);
    await screen.findByText('First Librarian (Librarian)');
    fireEvent.click(screen.getByRole('button', { name: 'Sign Out' }));
    await signInAsSecond();
    await screen.findByText('Existing Book');
    await act(async () => { pending.resolve([{ ...book, title: 'Old session book' }]); await pending.promise; });
    expect(screen.queryByText('Old session book')).toBeNull();
    expect(screen.getByText('Existing Book')).toBeTruthy();
  });

  it('clears a reminder draft and target when a different librarian signs in', async () => {
    vi.mocked(api.getOverdueBooks).mockResolvedValue([{
      id: 8, bookId: book.id, userId: 3, title: book.title, author: book.author,
      fullName: 'Reader Name', email: 'reader@example.com', borrowedAt: '2026-01-01',
      dueDate: '2026-01-15', returnedAt: null,
    }]);
    render(<App />);
    await screen.findByText('Existing Book');
    fireEvent.click(screen.getByRole('button', { name: /Overdue & Reminders/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Send Reminder' }));
    fireEvent.change(screen.getByLabelText('Reminder Message'), { target: { value: 'Private reminder draft' } });
    fireEvent.click(screen.getByRole('button', { name: 'Sign Out' }));
    await signInAsSecond();
    expect(screen.queryByLabelText('Reminder Message')).toBeNull();
    fireEvent.click(await screen.findByRole('button', { name: /Overdue & Reminders/ }));
    fireEvent.click(await screen.findByRole('button', { name: 'Send Reminder' }));
    expect((screen.getByLabelText('Reminder Message') as HTMLTextAreaElement).value).not.toContain('Private reminder draft');
  });

  it('clears reader borrowing dialogs and resets reader tabs between sessions', async () => {
    const reader: User = { ...first, role: 'Reader', fullName: 'First Reader' };
    const nextReader: User = { ...reader, id: 4, fullName: 'Next Reader' };
    vi.mocked(api.getMe).mockResolvedValue(reader);
    vi.mocked(api.login).mockResolvedValue({ token: 'next-reader-token', user: nextReader });
    vi.spyOn(api, 'getMyBorrowedBooks').mockResolvedValue([]);
    vi.spyOn(api, 'getMyHistory').mockResolvedValue([]);
    vi.spyOn(api, 'getMyReminders').mockResolvedValue([]);
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: 'Borrow' }));
    fireEvent.change(screen.getByLabelText('Loan Duration (days, 0 = default 14)'), { target: { value: '31' } });
    fireEvent.click(screen.getByRole('button', { name: /My Loans/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Sign Out' }));
    fireEvent.change(screen.getByLabelText('Email'), { target: { value: 'next@example.com' } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'password' } });
    const form = screen.getByLabelText('Email').closest('form');
    if (!form) throw new Error('Login form not found');
    fireEvent.submit(form);
    await screen.findByText('Next Reader (Reader)');
    expect(screen.queryByLabelText('Loan Duration (days, 0 = default 14)')).toBeNull();
    fireEvent.click(await screen.findByRole('button', { name: 'Borrow' }));
    expect((screen.getByLabelText('Loan Duration (days, 0 = default 14)') as HTMLInputElement).value).toBe('14');
  });

  it('ignores a superseded login response after another login succeeds', async () => {
    localStorage.clear();
    const pending = deferred<{ token: string; user: User }>();
    vi.mocked(api.login).mockReturnValueOnce(pending.promise).mockResolvedValueOnce({ token: 'second-token', user: second });
    render(<App />);
    const email = await screen.findByLabelText('Email');
    fireEvent.change(email, { target: { value: first.email } });
    fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'password' } });
    const form = email.closest('form');
    if (!form) throw new Error('Login form not found');
    fireEvent.submit(form);
    fireEvent.change(email, { target: { value: second.email } });
    fireEvent.submit(form);
    await screen.findByText('Second Librarian (Librarian)');
    await act(async () => { pending.resolve({ token: 'old-token', user: first }); await pending.promise; });
    expect(localStorage.getItem('sharp_and_rusty_library_token')).toBe('second-token');
    expect(screen.getByText('Second Librarian (Librarian)')).toBeTruthy();
    expect(api.listBooks).toHaveBeenCalledTimes(1);
  });
});
