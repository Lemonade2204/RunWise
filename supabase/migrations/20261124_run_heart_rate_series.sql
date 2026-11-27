-- Heart rate during each run, for the graph on Run details. Saved with the run so the graph still
-- shows when Health Connect on this phone doesn't have the samples (another phone, a reinstall,
-- older runs). Format: [{"s": seconds since the start, "bpm": 142}, ...], at most ~300 points.

alter table public.runs
    add column if not exists heart_rate_series jsonb;

-- Runs are already readable and writable by their owner (row level security), so the new column
-- needs no extra policy.
