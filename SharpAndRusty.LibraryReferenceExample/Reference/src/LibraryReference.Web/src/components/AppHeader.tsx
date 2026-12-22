import { API_BASE_URL } from '../api';
import type { User } from '../types';

interface AppHeaderProps {
  apiHealthy: boolean | null;
  currentUser: User | null;
  onLogout: () => void;
}

export function AppHeader({ apiHealthy, currentUser, onLogout }: AppHeaderProps) {
  return (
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
            <button className="btn btn-secondary" onClick={onLogout}>
              Sign Out
            </button>
          </>
        )}
      </div>
    </header>
  );
}
