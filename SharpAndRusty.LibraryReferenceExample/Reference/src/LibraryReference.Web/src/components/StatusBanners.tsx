export interface BannerError {
  status?: number;
  message: string;
  details: string[];
}

interface StatusBannersProps {
  error: BannerError | null;
  notice: string | null;
  onDismissError: () => void;
  onDismissNotice: () => void;
}

export function StatusBanners({
  error,
  notice,
  onDismissError,
  onDismissNotice,
}: StatusBannersProps) {
  return (
    <>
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
          <button className="close-btn" onClick={onDismissError}>
            ×
          </button>
        </div>
      )}

      {notice && (
        <div className="banner banner-ok" role="status">
          <span>{notice}</span>
          <button className="close-btn" onClick={onDismissNotice}>
            ×
          </button>
        </div>
      )}
    </>
  );
}
