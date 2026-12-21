export type UserRole = 'Librarian' | 'Reader';

export interface User {
  id: number;
  fullName: string;
  email: string;
  role: UserRole;
  isActive: boolean;
  createdAt: string;
  updatedAt: string;
}

export interface AuthResponse {
  token: string;
  user: User;
}

export interface AuthStatusResponse {
  initialized: boolean;
}

export interface Book {
  id: number;
  title: string;
  author: string;
  description?: string | null;
  yearOfPublication?: number | null;
  available: boolean;
  createdAt: string;
  updatedAt: string;
  version: number;
}

export interface BookInput {
  title: string;
  author: string;
  description?: string | null;
  yearOfPublication?: number | null;
  version?: number | null;
}

export interface BorrowRecord {
  id: number;
  bookId: number;
  userId: number;
  borrowedAt: string;
  dueDate: string;
  returnedAt: string | null;
}

export interface ReturnRecord {
  id: number;
  bookId: number;
  userId: number;
  returnedByUserId: number | null;
  message: string;
}

export interface BorrowedBookRow {
  id: number;
  bookId: number;
  userId: number;
  borrowedAt: string;
  dueDate: string;
  returnedAt: string | null;
  title: string;
  author: string;
}

export interface OverdueBookRow extends BorrowedBookRow {
  fullName: string;
  email: string;
}

export interface Reminder {
  id: number;
  userId: number;
  bookId: number | null;
  bookTitle: string | null;
  sentByUserId: number;
  sentByName: string;
  message: string;
  createdAt: string;
  readAt: string | null;
}

export interface ProblemDetails {
  title?: string;
  status?: number;
  detail?: string;
  errors?: Record<string, string[]>;
}
