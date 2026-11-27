-- Food allergies and foods to avoid, asked right after sign-up (Profile setup) and editable in
-- Profile. The app hides matching foods from food recommendations and search.
-- allergies holds keys from the app's list: peanuts, tree_nuts, milk, eggs, fish, shellfish, soy,
-- wheat, sesame, pork. foods_to_avoid is the runner's own comma-separated list.

alter table public.profiles
    add column if not exists allergies text[] not null default '{}',
    add column if not exists foods_to_avoid text;

-- Profiles are already readable and updatable by their owner (row level security), so the new
-- columns need no extra policy.
