import type {
  AuthResponse,
  AuthStatusResponse,
  Book,
  BookInput,
  BorrowedBookRow,
  BorrowRecord,
  OverdueBookRow,
  ProblemDetails,
  Reminder,
  ReturnRecord,
  User,
} from './types';

export const API_BASE_URL = (
  import.meta.env.VITE_API_BASE_URL ?? 'http://localhost:5200'
).replace(/\/$/, '');

const TOKEN_STORAGE_KEY = 'sharp_and_rusty_library_token';

export function getStoredToken(): string | null {
  return localStorage.getItem(TOKEN_STORAGE_KEY);
}

export function setStoredToken(token: string | null): void {
  if (token) {
    localStorage.setItem(TOKEN_STORAGE_KEY, token);
  } else {
    localStorage.removeItem(TOKEN_STORAGE_KEY);
  }
}

export class ApiError extends Error {
  readonly status: number;
  readonly details: string[];

  constructor(status: number, message: string, details: string[] = []) {
    super(message);
    this.status = status;
    this.details = details;
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const token = getStoredToken();
  const headers: Record<string, string> = {
    'Content-Type': 'application/json',
    ...(init?.headers as Record<string, string> | undefined),
  };

  if (token) {
    headers['Authorization'] = `Bearer ${token}`;
  }

  const response = await fetch(`${API_BASE_URL}${path}`, {
    ...init,
    headers,
  });

  if (!response.ok) {
    let message = `Request failed (${response.status})`;
    const details: string[] = [];

    try {
      const problem = (await response.json()) as ProblemDetails;
      if (problem.detail) {
        message = problem.detail;
      } else if (problem.title) {
        message = problem.title;
      }
      if (problem.errors) {
        for (const [field, messages] of Object.entries(problem.errors)) {
          for (const msg of messages) {
            details.push(field ? `${field}: ${msg}` : msg);
          }
        }
      }
    } catch {
      // Non-JSON error body
    }

    throw new ApiError(response.status, message, details);
  }

  if (response.status === 204) {
    return undefined as T;
  }

  return (await response.json()) as T;
}

export const api = {
  // Health
  checkReady: async (): Promise<boolean> => {
    try {
      const res = await fetch(`${API_BASE_URL}/health/ready`);
      return res.ok;
    } catch {
      return false;
    }
  },

  // Auth
  getAuthStatus: () => request<AuthStatusResponse>('/auth/status'),
  setupInitialLibrarian: (
    fullName: string,
    email: string,
    password: string,
    setupSecret?: string,
  ) =>
    request<AuthResponse>('/auth/setup', {
      method: 'POST',
      headers: setupSecret ? { 'X-Setup-Secret': setupSecret } : undefined,
      body: JSON.stringify({ fullName, email, password }),
    }),
  registerReader: (fullName: string, email: string, password: string) =>
    request<AuthResponse>('/auth/register', {
      method: 'POST',
      body: JSON.stringify({ fullName, email, password }),
    }),
  login: (email: string, password: string) =>
    request<AuthResponse>('/auth/login', {
      method: 'POST',
      body: JSON.stringify({ email, password }),
    }),
  getMe: () => request<User>('/auth/me'),

  // Books
  listBooks: (search?: string) => {
    const query = search?.trim() ? `?search=${encodeURIComponent(search.trim())}` : '';
    return request<Book[]>(`/books${query}`);
  },
  createBook: (input: BookInput) =>
    request<Book>('/books', { method: 'POST', body: JSON.stringify(input) }),
  updateBook: (id: number, input: BookInput) =>
    request<Book>(`/books/${id}`, { method: 'PUT', body: JSON.stringify(input) }),
  deleteBook: (id: number) => request<void>(`/books/${id}`, { method: 'DELETE' }),

  // Borrowing
  borrowBook: (bookId: number, days: number) =>
    request<BorrowRecord>('/books/borrow', {
      method: 'POST',
      body: JSON.stringify({ bookId, days }),
    }),
  returnBook: (bookId: number) =>
    request<ReturnRecord>('/books/return', {
      method: 'POST',
      body: JSON.stringify({ bookId }),
    }),
  returnBookOnBehalf: (bookId: number, userId: number) =>
    request<ReturnRecord>(`/books/${bookId}/return-for/${userId}`, { method: 'POST' }),
  getMyBorrowedBooks: () => request<BorrowedBookRow[]>('/books/my-borrowed'),
  getOverdueBooks: () => request<OverdueBookRow[]>('/books/overdue'),

  // Users (Librarian) & History
  listUsers: () => request<User[]>('/users'),
  createLibrarian: (fullName: string, email: string, password: string) =>
    request<User>('/users/librarians', {
      method: 'POST',
      body: JSON.stringify({ fullName, email, password }),
    }),
  deactivateUser: (id: number) =>
    request<User>(`/users/${id}/deactivate`, { method: 'POST' }),
  activateUser: (id: number) =>
    request<User>(`/users/${id}/activate`, { method: 'POST' }),
  deleteUser: (id: number) => request<void>(`/users/${id}`, { method: 'DELETE' }),
  getUserHistory: (userId: number) =>
    request<BorrowedBookRow[]>(`/users/${userId}/history`),
  getMyHistory: () => request<BorrowedBookRow[]>('/users/me/history'),

  // Reminders
  sendReminder: (userId: number, message: string, bookId?: number | null) =>
    request<Reminder>('/reminders', {
      method: 'POST',
      body: JSON.stringify({ userId, message, bookId: bookId ?? null }),
    }),
  getMyReminders: () => request<Reminder[]>('/reminders/my'),
  markReminderRead: (id: number) =>
    request<Reminder>(`/reminders/${id}/read`, { method: 'POST' }),
};
