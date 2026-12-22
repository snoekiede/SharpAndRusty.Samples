import { FormEvent } from 'react';

interface SearchBarProps {
  searchQuery: string;
  onSearchQueryChange: (value: string) => void;
  onSubmit: (e: FormEvent) => void;
  onClear: () => void;
}

export function SearchBar({
  searchQuery,
  onSearchQueryChange,
  onSubmit,
  onClear,
}: SearchBarProps) {
  return (
    <form onSubmit={onSubmit} className="search-bar">
      <input
        value={searchQuery}
        onChange={(e) => onSearchQueryChange(e.target.value)}
        placeholder="Search title, author, description..."
      />
      <button type="submit" className="btn btn-secondary btn-sm">
        Search
      </button>
      {searchQuery && (
        <button
          type="button"
          className="btn btn-secondary btn-sm"
          onClick={onClear}
        >
          Clear
        </button>
      )}
    </form>
  );
}
