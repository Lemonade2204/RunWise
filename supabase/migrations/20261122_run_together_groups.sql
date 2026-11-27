    -- Run Together, part 6: groups of up to 5 runners (host included) and a length the host picks
    -- (1-30 days). Run this once in the Supabase SQL editor, after all the earlier run_together files.
    --
    -- How a challenge works now:
    --   1. The host creates it (choosing the length) and gets a code. Status 'waiting' = the lobby.
    --   2. Friends join with the code, up to 5 runners in total.
    --   3. The host presses Start (needs at least 2 runners). Nobody can join after that.
    --   4. It runs for the chosen number of days (or until the host ends it early). Most km wins.
    -- Existing 1-vs-1 challenges are converted into groups of two, so history is kept.

    alter table public.challenges add column if not exists duration_days int not null default 7;
    alter table public.challenges add column if not exists max_players int not null default 5;
    do $$ begin
        alter table public.challenges add constraint challenges_duration_days_check check (duration_days between 1 and 30);
    exception when duplicate_object then null; end $$;
    do $$ begin
        alter table public.challenges add constraint challenges_max_players_check check (max_players between 2 and 5);
    exception when duplicate_object then null; end $$;

    -- Who is in each challenge. left_at is set when someone leaves a running challenge.
    create table if not exists public.challenge_members (
        challenge_id  uuid not null references public.challenges (id) on delete cascade,
        user_id       uuid not null references auth.users (id) on delete cascade,
        joined_at     timestamptz not null default now(),
        shares_routes boolean not null default false,
        left_at       timestamptz,
        primary key (challenge_id, user_id)
    );
    create index if not exists challenge_members_user_idx on public.challenge_members (user_id);

    -- The old 1-vs-1 challenges become groups of two
    insert into public.challenge_members (challenge_id, user_id, joined_at, shares_routes)
    select id, creator_id, created_at, creator_shares_routes from public.challenges
    on conflict do nothing;
    insert into public.challenge_members (challenge_id, user_id, joined_at, shares_routes)
    select id, opponent_id, coalesce(starts_at, created_at), opponent_shares_routes
    from public.challenges where opponent_id is not null
    on conflict do nothing;

    -- Membership check that ignores row level security (a policy on challenge_members can't query
    -- challenge_members itself without looping)
    create or replace function public.is_challenge_member(p_challenge uuid, p_user uuid)
    returns boolean
    language sql stable security definer set search_path = public
    as $$
        select exists (select 1 from public.challenge_members where challenge_id = p_challenge and user_id = p_user);
    $$;

    alter table public.challenge_members enable row level security;

    drop policy if exists "Participants can read their challenges" on public.challenges;
    drop policy if exists "Members can read their challenges" on public.challenges;
    create policy "Members can read their challenges" on public.challenges
        for select using (public.is_challenge_member(id, auth.uid()));

    drop policy if exists "Members can read their group" on public.challenge_members;
    create policy "Members can read their group" on public.challenge_members
        for select using (public.is_challenge_member(challenge_id, auth.uid()));

    -- The name shown for a runner (same as part 5; repeated so this file works on its own)
    create or replace function public.challenge_display_name(p_user uuid)
    returns text
    language sql stable security definer set search_path = public
    as $$
        select coalesce(
            (select nullif(trim(username), '') from public.profiles where id = p_user),
            (select coalesce(nullif(trim(raw_user_meta_data ->> 'username'), ''),
                            nullif(trim(raw_user_meta_data ->> 'full_name'), ''),
                            nullif(trim(raw_user_meta_data ->> 'name'), ''))
            from auth.users where id = p_user),
            'Runner');
    $$;

    -- In a lobby or a running challenge (and hasn't left it)
    create or replace function public.has_open_challenge(p_user uuid)
    returns boolean
    language sql stable security definer set search_path = public
    as $$
        select exists (
            select 1
            from public.challenges c
            join public.challenge_members m on m.challenge_id = c.id
            where m.user_id = p_user and m.left_at is null
            and (c.status = 'waiting' or (c.status = 'active' and c.ends_at > now()))
        );
    $$;

    drop function if exists public.create_challenge(boolean);
    drop function if exists public.create_challenge();
    create or replace function public.create_challenge(p_share_routes boolean default false, p_days int default 7)
    returns public.challenges
    language plpgsql volatile security definer set search_path = public
    as $$
    declare
        uid      uuid := auth.uid();
        alphabet text := 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789';
        new_code text;
        result   public.challenges;
    begin
        if uid is null then raise exception 'Sign in to start a challenge'; end if;
        if p_days is null or p_days < 1 or p_days > 30 then raise exception 'A challenge lasts 1 to 30 days'; end if;
        if public.has_open_challenge(uid) then raise exception 'You already have a challenge going'; end if;

        loop
            new_code := '';
            for i in 1..6 loop
                new_code := new_code || substr(alphabet, 1 + floor(random() * length(alphabet))::int, 1);
            end loop;
            exit when not exists (select 1 from public.challenges where code = new_code);
        end loop;

        insert into public.challenges (code, creator_id, creator_shares_routes, duration_days, max_players)
        values (new_code, uid, coalesce(p_share_routes, false), p_days, 5)
        returning * into result;

        insert into public.challenge_members (challenge_id, user_id, shares_routes)
        values (result.id, uid, coalesce(p_share_routes, false));
        return result;
    end;
    $$;

    -- Joins a lobby by code. The challenge doesn't start until the host presses Start.
    drop function if exists public.join_challenge(text, boolean);
    drop function if exists public.join_challenge(text);
    create or replace function public.join_challenge(p_code text, p_share_routes boolean default false)
    returns public.challenges
    language plpgsql volatile security definer set search_path = public
    as $$
    declare
        uid uuid := auth.uid();
        c   public.challenges;
    begin
        if uid is null then raise exception 'Sign in to join a challenge'; end if;

        -- locked so two people can't take the last place at once
        select * into c from public.challenges where code = upper(trim(p_code)) for update;
        if not found then raise exception 'No challenge with that code'; end if;
        if c.creator_id = uid then raise exception 'That''s your own code - send it to your friends'; end if;
        if exists (select 1 from public.challenge_members where challenge_id = c.id and user_id = uid and left_at is null)
        and c.status = 'waiting' then
            return c;   -- already in this lobby
        end if;
        if c.status <> 'waiting' then raise exception 'That challenge has already started or was cancelled'; end if;
        if public.has_open_challenge(uid) then raise exception 'You already have a challenge going'; end if;
        if (select count(*) from public.challenge_members where challenge_id = c.id and left_at is null) >= c.max_players then
            raise exception 'That challenge is full (% runners)', c.max_players;
        end if;

        insert into public.challenge_members (challenge_id, user_id, shares_routes)
        values (c.id, uid, coalesce(p_share_routes, false))
        on conflict (challenge_id, user_id)
        do update set left_at = null, joined_at = now(), shares_routes = excluded.shares_routes;
        return c;
    end;
    $$;

    -- Host only: starts the clock (at least 2 runners). Nobody can join after this.
    create or replace function public.start_challenge(p_id uuid)
    returns public.challenges
    language plpgsql volatile security definer set search_path = public
    as $$
    declare
        c public.challenges;
    begin
        select * into c from public.challenges where id = p_id for update;
        if not found or auth.uid() is distinct from c.creator_id then
            raise exception 'Only the host can start the challenge';
        end if;
        if c.status <> 'waiting' then raise exception 'This challenge has already started'; end if;
        if (select count(*) from public.challenge_members where challenge_id = c.id and left_at is null) < 2 then
            raise exception 'Wait for at least one friend to join';
        end if;

        update public.challenges
        set status = 'active', starts_at = now(), ends_at = now() + make_interval(days => c.duration_days)
        where id = p_id
        returning * into c;
        return c;
    end;
    $$;

    -- Lobby: the host cancels it, others just leave. Running: the host leaving cancels it for
    -- everyone; anyone else drops out (and it's cancelled if fewer than 2 runners are left).
    create or replace function public.leave_challenge(p_id uuid)
    returns void
    language plpgsql volatile security definer set search_path = public
    as $$
    declare
        c   public.challenges;
        uid uuid := auth.uid();
    begin
        select * into c from public.challenges where id = p_id for update;
        if not found or not exists (select 1 from public.challenge_members where challenge_id = p_id and user_id = uid and left_at is null) then
            return;
        end if;

        if c.status = 'waiting' then
            if uid = c.creator_id then
                update public.challenges set status = 'cancelled' where id = p_id;
            else
                delete from public.challenge_members where challenge_id = p_id and user_id = uid;
            end if;
        elsif c.status = 'active' and c.ends_at > now() then
            if uid = c.creator_id then
                update public.challenges set status = 'cancelled' where id = p_id;
            else
                update public.challenge_members set left_at = now() where challenge_id = p_id and user_id = uid;
                if (select count(*) from public.challenge_members where challenge_id = p_id and left_at is null) < 2 then
                    update public.challenges set status = 'cancelled' where id = p_id;
                end if;
            end if;
        end if;
    end;
    $$;

    create or replace function public.set_route_sharing(p_id uuid, p_share boolean)
    returns void
    language plpgsql volatile security definer set search_path = public
    as $$
    begin
        update public.challenge_members
        set shares_routes = p_share
        where challenge_id = p_id and user_id = auth.uid();
    end;
    $$;

    -- Everyone still in the challenge, in the order they joined, with their totals so far
    -- (all zero in the lobby). Totals only.
    drop function if exists public.challenge_standings(uuid);
    create or replace function public.challenge_standings(p_id uuid)
    returns table (user_id uuid, display_name text, distance_km double precision, run_count int,
                duration_seconds int, is_me boolean, is_host boolean, shares_routes boolean,
                joined_at timestamptz)
    language plpgsql stable security definer set search_path = public
    as $$
    #variable_conflict use_column
    declare
        c public.challenges;
    begin
        select * into c from public.challenges where id = p_id;
        if not found or not public.is_challenge_member(p_id, auth.uid()) then
            raise exception 'Not your challenge';
        end if;

        return query
        select m.user_id,
            public.challenge_display_name(m.user_id),
            coalesce(sum(r.distance_km), 0)::double precision,
            count(r.id)::int,
            coalesce(sum(r.duration_seconds), 0)::int,
            m.user_id = auth.uid(),
            m.user_id = c.creator_id,
            m.shares_routes,
            m.joined_at
        from public.challenge_members m
        left join public.runs r
                on r.user_id = m.user_id
                and c.starts_at is not null
                and r.datecreated >= c.starts_at
                and r.datecreated < c.ends_at
        where m.challenge_id = p_id and m.left_at is null
        group by m.user_id, m.shares_routes, m.joined_at
        order by m.joined_at;
    end;
    $$;

    -- Every run of everyone in the challenge, once it has ended. Routes only for runners who share.
    create or replace function public.challenge_summary(p_id uuid)
    returns table (user_id uuid, is_me boolean, display_name text, started_at timestamptz,
                distance_km double precision, duration_seconds int, calories int,
                max_speed double precision, route jsonb)
    language plpgsql stable security definer set search_path = public
    as $$
    #variable_conflict use_column
    declare
        c public.challenges;
    begin
        select * into c from public.challenges where id = p_id;
        if not found or not public.is_challenge_member(p_id, auth.uid()) then
            raise exception 'Not your challenge';
        end if;
        if c.status <> 'active' or c.ends_at > now() then
            raise exception 'The summary is ready when the challenge ends';
        end if;

        return query
        select r.user_id,
            r.user_id = auth.uid(),
            public.challenge_display_name(r.user_id),
            r.datecreated::timestamptz,
            coalesce(r.distance_km, 0)::double precision,
            coalesce(r.duration_seconds, 0)::int,
            coalesce(r.calories, 0)::int,
            r.max_speed::double precision,
            case when m.shares_routes then public.challenge_trim_route(r.route_points::jsonb, 0) end
        from public.runs r
        join public.challenge_members m
            on m.challenge_id = c.id and m.user_id = r.user_id and m.left_at is null
        where r.datecreated >= c.starts_at
        and r.datecreated < c.ends_at
        order by r.datecreated;
    end;
    $$;

    -- The caller's newest challenge they're still in (lobby, running, finished or cancelled)
    create or replace function public.my_current_challenge()
    returns setof public.challenges
    language sql stable security definer set search_path = public
    as $$
        select c.*
        from public.challenges c
        join public.challenge_members m on m.challenge_id = c.id
        where m.user_id = auth.uid() and m.left_at is null
        order by c.created_at desc
        limit 1;
    $$;

    -- Finished challenges the caller took part in until the end, newest first
    create or replace function public.my_finished_challenges(p_limit int default 50)
    returns setof public.challenges
    language sql stable security definer set search_path = public
    as $$
        select c.*
        from public.challenges c
        join public.challenge_members m on m.challenge_id = c.id
        where m.user_id = auth.uid() and m.left_at is null
        and c.status = 'active' and c.ends_at <= now()
        order by c.ends_at desc
        limit greatest(1, least(coalesce(p_limit, 50), 100));
    $$;

    grant execute on function public.is_challenge_member(uuid, uuid) to authenticated;
    revoke all on function public.create_challenge(boolean, int) from public, anon;
    revoke all on function public.join_challenge(text, boolean) from public, anon;
    revoke all on function public.start_challenge(uuid) from public, anon;
    revoke all on function public.leave_challenge(uuid) from public, anon;
    revoke all on function public.set_route_sharing(uuid, boolean) from public, anon;
    revoke all on function public.challenge_standings(uuid) from public, anon;
    revoke all on function public.challenge_summary(uuid) from public, anon;
    revoke all on function public.my_current_challenge() from public, anon;
    revoke all on function public.my_finished_challenges(int) from public, anon;
    grant execute on function public.create_challenge(boolean, int) to authenticated;
    grant execute on function public.join_challenge(text, boolean) to authenticated;
    grant execute on function public.start_challenge(uuid) to authenticated;
    grant execute on function public.leave_challenge(uuid) to authenticated;
    grant execute on function public.set_route_sharing(uuid, boolean) to authenticated;
    grant execute on function public.challenge_standings(uuid) to authenticated;
    grant execute on function public.challenge_summary(uuid) to authenticated;
    grant execute on function public.my_current_challenge() to authenticated;
    grant execute on function public.my_finished_challenges(int) to authenticated;
