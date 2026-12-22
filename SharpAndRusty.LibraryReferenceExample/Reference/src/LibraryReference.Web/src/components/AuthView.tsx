import { FormEvent } from 'react';

export type AuthMode = 'login' | 'register';

interface AuthViewProps {
  initialized: boolean | null;
  authMode: AuthMode;
  authFullName: string;
  authEmail: string;
  authPassword: string;
  setupSecret: string;
  onAuthModeChange: (mode: AuthMode) => void;
  onFullNameChange: (value: string) => void;
  onEmailChange: (value: string) => void;
  onPasswordChange: (value: string) => void;
  onSetupSecretChange: (value: string) => void;
  onInitialSetup: (e: FormEvent) => void;
  onLogin: (e: FormEvent) => void;
  onRegisterReader: (e: FormEvent) => void;
}

export function AuthView({
  initialized,
  authMode,
  authFullName,
  authEmail,
  authPassword,
  setupSecret,
  onAuthModeChange,
  onFullNameChange,
  onEmailChange,
  onPasswordChange,
  onSetupSecretChange,
  onInitialSetup,
  onLogin,
  onRegisterReader,
}: AuthViewProps) {
  if (initialized === null) {
    return (
      <section className="card auth-card">
        <p className="muted">Connecting to the library backend...</p>
      </section>
    );
  }

  if (initialized === false) {
    return (
      <section className="card auth-card">
        <h2>Initial Librarian Setup</h2>
        <p className="muted">
          No librarian exists yet. Create the first Librarian account to initialize
          the library. Passwords are stored as salted hashes.
        </p>
        <form onSubmit={onInitialSetup} className="form">
          <label>
            Full Name
            <input
              value={authFullName}
              onChange={(e) => onFullNameChange(e.target.value)}
              placeholder="Ada Lovelace"
            />
          </label>
          <label>
            Email (Login)
            <input
              type="email"
              value={authEmail}
              onChange={(e) => onEmailChange(e.target.value)}
              placeholder="librarian@library.local"
            />
          </label>
          <label>
            Password (min 6 characters)
            <input
              type="password"
              value={authPassword}
              onChange={(e) => onPasswordChange(e.target.value)}
              placeholder="••••••••"
            />
          </label>
          <label>
            Setup secret (required outside Development)
            <input
              type="password"
              value={setupSecret}
              onChange={(e) => onSetupSecretChange(e.target.value)}
              autoComplete="off"
            />
          </label>
          <button type="submit" className="btn btn-primary">
            Create Initial Librarian
          </button>
        </form>
      </section>
    );
  }

  return (
    <section className="card auth-card">
      <div className="tabs">
        <button
          className={`tab ${authMode === 'login' ? 'active' : ''}`}
          onClick={() => onAuthModeChange('login')}
        >
          Sign In
        </button>
        <button
          className={`tab ${authMode === 'register' ? 'active' : ''}`}
          onClick={() => onAuthModeChange('register')}
        >
          Reader Sign Up
        </button>
      </div>

      {authMode === 'login' ? (
        <form onSubmit={onLogin} className="form">
          <label>
            Email
            <input
              type="email"
              value={authEmail}
              onChange={(e) => onEmailChange(e.target.value)}
              placeholder="you@example.com"
            />
          </label>
          <label>
            Password
            <input
              type="password"
              value={authPassword}
              onChange={(e) => onPasswordChange(e.target.value)}
              placeholder="••••••••"
            />
          </label>
          <button type="submit" className="btn btn-primary">
            Sign In
          </button>
        </form>
      ) : (
        <form onSubmit={onRegisterReader} className="form">
          <label>
            Full Name
            <input
              value={authFullName}
              onChange={(e) => onFullNameChange(e.target.value)}
              placeholder="Grace Hopper"
            />
          </label>
          <label>
            Email
            <input
              type="email"
              value={authEmail}
              onChange={(e) => onEmailChange(e.target.value)}
              placeholder="grace@example.com"
            />
          </label>
          <label>
            Password (min 6 characters)
            <input
              type="password"
              value={authPassword}
              onChange={(e) => onPasswordChange(e.target.value)}
              placeholder="••••••••"
            />
          </label>
          <button type="submit" className="btn btn-primary">
            Register as Reader
          </button>
        </form>
      )}
    </section>
  );
}
