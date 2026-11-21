-- Run Together, part 2: the end-of-challenge summary with both runners' routes.
-- Run this once in the Supabase SQL editor, after 20261120_run_together_challenges.sql.
--
-- Route sharing is opt-in per person (default off). Even when shared, the server cuts the first
-- and last 200 m of every route before sending it, so nobody's start/finish (usually home) shows.
-- Routes are only handed out once the challenge has ended, never live.

alter table public.challenges add column if not exists creator_shares_routes  boolean not null default false;
alter table public.challenges add column if not exists opponent_shares_routes boolean not null default false;

-- create/join now take the sharing choice. The old versions are dropped so calls aren't ambiguous.
drop function if exists public.create_challenge();
drop function if exists public.join_challenge(text);

create or replace function public.create_challenge(p_share_routes boolean default false)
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
    if public.has_open_challenge(uid) then raise exception 'You already have a challenge going'; end if;

    loop
        new_code := '';
        for i in 1..6 loop
            new_code := new_code || substr(alphabet, 1 + floor(random() * length(alphabet))::int, 1);
        end loop;
        exit when not exists (select 1 from public.challenges where code = new_code);
    end loop;

    insert into public.challenges (code, creator_id, creator_shares_routes)
    values (new_code, uid, coalesce(p_share_routes, false))
    returning * into result;
    return result;
end;
$$;

create or replace function public.join_challenge(p_code text, p_share_routes boolean default false)
returns public.challenges
language plpgsql volatile security definer set search_path = public
as $$
declare
    uid uuid := auth.uid();
    c   public.challenges;
begin
    if uid is null then raise exception 'Sign in to join a challenge'; end if;

    select * into c from public.challenges where code = upper(trim(p_code)) for update;
    if not found then raise exception 'No challenge with that code'; end if;
    if c.creator_id = uid then raise exception 'That''s your own code - send it to a friend'; end if;
    if c.status <> 'waiting' then raise exception 'That challenge has already started or was cancelled'; end if;
    if public.has_open_challenge(uid) then raise exception 'You already have a challenge going'; end if;

    update public.challenges
       set opponent_id = uid, status = 'active', starts_at = now(), ends_at = now() + interval '7 days',
           opponent_shares_routes = coalesce(p_share_routes, false)
     where id = c.id
    returning * into c;
    return c;
end;
$$;

-- Turns route sharing on or off for the caller's side of a challenge (any time)
create or replace function public.set_route_sharing(p_id uuid, p_share boolean)
returns void
language plpgsql volatile security definer set search_path = public
as $$
begin
    update public.challenges
       set creator_shares_routes  = case when creator_id  = auth.uid() then p_share else creator_shares_routes end,
           opponent_shares_routes = case when opponent_id = auth.uid() then p_share else opponent_shares_routes end
     where id = p_id
       and (creator_id = auth.uid() or opponent_id = auth.uid());
end;
$$;

-- A route ([{latitude, longitude, ...}, ...]) as [[lat, lon], ...] with the first and last
-- p_trim_m metres removed and at most p_max_points points. Null when it's too short to show
-- anything once both ends are hidden.
create or replace function public.challenge_trim_route(p_points jsonb, p_trim_m double precision default 200,
                                                       p_max_points int default 300)
returns jsonb
language plpgsql immutable set search_path = public
as $$
declare
    lat      double precision[];
    lon      double precision[];
    cum      double precision[];
    n        int;
    total    double precision;
    d        double precision;
    first_i  int;
    last_i   int;
    step     int;
    i        int;
    last_out int;
    result   jsonb := '[]'::jsonb;
begin
    if p_points is null or jsonb_typeof(p_points) <> 'array' then return null; end if;

    select array_agg((e ->> 'latitude')::double precision order by ord),
           array_agg((e ->> 'longitude')::double precision order by ord)
      into lat, lon
      from jsonb_array_elements(p_points) with ordinality as t (e, ord)
     where (e ->> 'latitude') is not null and (e ->> 'longitude') is not null
       and not ((e ->> 'latitude')::double precision = 0 and (e ->> 'longitude')::double precision = 0);

    n := coalesce(array_length(lat, 1), 0);
    if n < 2 then return null; end if;

    -- distance along the route (haversine, metres)
    cum := array[0::double precision];
    for i in 2..n loop
        d := 2 * 6371000 * asin(least(1, sqrt(
                 power(sin(radians(lat[i] - lat[i - 1]) / 2), 2) +
                 cos(radians(lat[i - 1])) * cos(radians(lat[i])) * power(sin(radians(lon[i] - lon[i - 1]) / 2), 2))));
        cum := cum || (cum[i - 1] + d);
    end loop;
    total := cum[n];
    if total < 2 * p_trim_m + 100 then return null; end if;

    first_i := 1;
    while cum[first_i] < p_trim_m loop first_i := first_i + 1; end loop;
    last_i := n;
    while total - cum[last_i] < p_trim_m loop last_i := last_i - 1; end loop;
    if last_i - first_i < 1 then return null; end if;

    step := greatest(1, ceil((last_i - first_i + 1)::numeric / p_max_points)::int);
    i := first_i;
    while i <= last_i loop
        result := result || jsonb_build_array(jsonb_build_array(round(lat[i]::numeric, 5), round(lon[i]::numeric, 5)));
        last_out := i;
        i := i + step;
    end loop;
    if last_out <> last_i then
        result := result || jsonb_build_array(jsonb_build_array(round(lat[last_i]::numeric, 5), round(lon[last_i]::numeric, 5)));
    end if;
    return result;
end;
$$;

-- Every run of both runners in the challenge week, once it has ended. Routes only for runners
-- who share them, already trimmed. No heart rate or other health data.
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
    if not found or auth.uid() is null or (auth.uid() <> c.creator_id and auth.uid() is distinct from c.opponent_id) then
        raise exception 'Not your challenge';
    end if;
    if c.status <> 'active' or c.ends_at > now() then
        raise exception 'The summary is ready when the challenge ends';
    end if;

    return query
    select r.user_id,
           r.user_id = auth.uid(),
           coalesce(nullif(trim(pr.username), ''), 'Runner'),
           r.datecreated::timestamptz,
           coalesce(r.distance_km, 0)::double precision,
           coalesce(r.duration_seconds, 0)::int,
           coalesce(r.calories, 0)::int,
           r.max_speed::double precision,
           case when (r.user_id = c.creator_id and c.creator_shares_routes)
                  or (r.user_id = c.opponent_id and c.opponent_shares_routes)
                then public.challenge_trim_route(r.route_points::jsonb)
           end
      from public.runs r
      left join public.profiles pr on pr.id = r.user_id
     where r.user_id in (c.creator_id, c.opponent_id)
       and r.datecreated >= c.starts_at
       and r.datecreated < c.ends_at
     order by r.datecreated;
end;
$$;

revoke all on function public.create_challenge(boolean) from public, anon;
revoke all on function public.join_challenge(text, boolean) from public, anon;
revoke all on function public.set_route_sharing(uuid, boolean) from public, anon;
revoke all on function public.challenge_trim_route(jsonb, double precision, int) from public, anon, authenticated;
revoke all on function public.challenge_summary(uuid) from public, anon;
grant execute on function public.create_challenge(boolean) to authenticated;
grant execute on function public.join_challenge(text, boolean) to authenticated;
grant execute on function public.set_route_sharing(uuid, boolean) to authenticated;
grant execute on function public.challenge_summary(uuid) to authenticated;
