-- Run Together: 1-vs-1 seven-day distance challenges, joined with an invite code.
-- Run this once in the Supabase SQL editor.
--
-- Privacy: the opponent never gets access to your runs table rows (routes, times, heart rate).
-- challenge_standings() only hands out totals for runs inside the challenge week.

create table if not exists public.challenges (
    id          uuid primary key default gen_random_uuid(),
    code        text not null unique,
    creator_id  uuid not null references auth.users (id) on delete cascade,
    opponent_id uuid references auth.users (id) on delete cascade,
    -- 'finished' isn't stored: an active challenge is finished once ends_at has passed
    status      text not null default 'waiting' check (status in ('waiting', 'active', 'cancelled')),
    created_at  timestamptz not null default now(),
    starts_at   timestamptz,
    ends_at     timestamptz,
    check (opponent_id is null or opponent_id <> creator_id)
);

create index if not exists challenges_creator_idx on public.challenges (creator_id);
create index if not exists challenges_opponent_idx on public.challenges (opponent_id);

alter table public.challenges enable row level security;

-- Participants can read their own challenges. There are no insert/update/delete policies:
-- every change goes through the functions below, which check the rules.
drop policy if exists "Participants can read their challenges" on public.challenges;
create policy "Participants can read their challenges" on public.challenges
    for select using (auth.uid() = creator_id or auth.uid() = opponent_id);

-- True while the user has a challenge waiting for a friend or still running
create or replace function public.has_open_challenge(p_user uuid)
returns boolean
language sql stable security definer set search_path = public
as $$
    select exists (
        select 1 from public.challenges c
        where (c.creator_id = p_user or c.opponent_id = p_user)
          and (c.status = 'waiting' or (c.status = 'active' and c.ends_at > now()))
    );
$$;

-- Starts a challenge and returns it with its invite code
create or replace function public.create_challenge()
returns public.challenges
language plpgsql volatile security definer set search_path = public
as $$
declare
    uid      uuid := auth.uid();
    -- no 0/O or 1/I, so codes are easy to read out loud
    alphabet text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
    new_code text;
    result   public.challenges;
begin
    if uid is null then raise exception 'Sign in to start a challenge'; end if;
    if public.has_open_challenge(uid) then raise exception 'You already have a challenge going'; end if;

    loop
        new_code := '';
        for i in 1..6 loop
            new_code := new_code || substr(alphabet, 1 + floor(random() * length(alphabet))::int, 1);
        end loop;
        exit when not exists (select 1 from public.challenges where code = new_code);
    end loop;

    insert into public.challenges (code, creator_id) values (new_code, uid) returning * into result;
    return result;
end;
$$;

-- Joins a friend's challenge by code. The 7 days start now.
create or replace function public.join_challenge(p_code text)
returns public.challenges
language plpgsql volatile security definer set search_path = public
as $$
declare
    uid uuid := auth.uid();
    c   public.challenges;
begin
    if uid is null then raise exception 'Sign in to join a challenge'; end if;

    -- locked so two people can't join the same challenge at once
    select * into c from public.challenges where code = upper(trim(p_code)) for update;
    if not found then raise exception 'No challenge with that code'; end if;
    if c.creator_id = uid then raise exception 'That''s your own code - send it to a friend'; end if;
    if c.status <> 'waiting' then raise exception 'That challenge has already started or was cancelled'; end if;
    if public.has_open_challenge(uid) then raise exception 'You already have a challenge going'; end if;

    update public.challenges
       set opponent_id = uid, status = 'active', starts_at = now(), ends_at = now() + interval '7 days'
     where id = c.id
    returning * into c;
    return c;
end;
$$;

-- Cancels a waiting challenge, or leaves one that's still running
create or replace function public.leave_challenge(p_id uuid)
returns void
language plpgsql volatile security definer set search_path = public
as $$
begin
    update public.challenges
       set status = 'cancelled'
     where id = p_id
       and (creator_id = auth.uid() or opponent_id = auth.uid())
       and (status = 'waiting' or (status = 'active' and ends_at > now()));
end;
$$;

-- Distance, run count and time of both runners inside the challenge week. Totals only.
create or replace function public.challenge_standings(p_id uuid)
returns table (user_id uuid, display_name text, distance_km double precision, run_count int,
               duration_seconds int, is_me boolean)
language plpgsql stable security definer set search_path = public
as $$
#variable_conflict use_column
declare
    c public.challenges;
begin
    select * into c from public.challenges where id = p_id;
    if not found or auth.uid() is null or (auth.uid() <> c.creator_id and auth.uid() is distinct from c.opponent_id) then
        raise exception 'Not your challenge';
    end if;

    return query
    select p.uid,
           coalesce(nullif(trim(pr.username), ''), 'Runner'),
           coalesce(sum(r.distance_km), 0)::double precision,
           count(r.id)::int,
           coalesce(sum(r.duration_seconds), 0)::int,
           p.uid = auth.uid()
      from (values (c.creator_id), (c.opponent_id)) as p (uid)
      left join public.profiles pr on pr.id = p.uid
      left join public.runs r
             on r.user_id = p.uid
            and c.starts_at is not null
            and r.datecreated >= c.starts_at
            and r.datecreated < c.ends_at
     where p.uid is not null
     group by p.uid, pr.username;
end;
$$;

revoke all on function public.has_open_challenge(uuid) from public, anon;
revoke all on function public.create_challenge() from public, anon;
revoke all on function public.join_challenge(text) from public, anon;
revoke all on function public.leave_challenge(uuid) from public, anon;
revoke all on function public.challenge_standings(uuid) from public, anon;
grant execute on function public.create_challenge() to authenticated;
grant execute on function public.join_challenge(text) to authenticated;
grant execute on function public.leave_challenge(uuid) to authenticated;
grant execute on function public.challenge_standings(uuid) to authenticated;
