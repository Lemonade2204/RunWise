-- Run Together, part 5: show each runner's real name instead of "Runner".
-- Run this once in the Supabase SQL editor, after 20261121_run_together_full_routes.sql.
--
-- The name used to come only from profiles.username, which is empty for some accounts even
-- though the name was saved at sign-up (auth user metadata). Now it falls back to that.

-- One-time fill: profiles without a username get the one from sign-up (only empty ones change)
update public.profiles p
   set username = trim(u.raw_user_meta_data ->> 'username')
  from auth.users u
 where u.id = p.id
   and coalesce(trim(p.username), '') = ''
   and coalesce(trim(u.raw_user_meta_data ->> 'username'), '') <> '';

-- The name to show for a runner: profile username, then the sign-up name, then the name from
-- Google sign-in. Never the email address.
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
           public.challenge_display_name(p.uid),
           coalesce(sum(r.distance_km), 0)::double precision,
           count(r.id)::int,
           coalesce(sum(r.duration_seconds), 0)::int,
           p.uid = auth.uid()
      from (values (c.creator_id), (c.opponent_id)) as p (uid)
      left join public.runs r
             on r.user_id = p.uid
            and c.starts_at is not null
            and r.datecreated >= c.starts_at
            and r.datecreated < c.ends_at
     where p.uid is not null
     group by p.uid;
end;
$$;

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
           public.challenge_display_name(r.user_id),
           r.datecreated::timestamptz,
           coalesce(r.distance_km, 0)::double precision,
           coalesce(r.duration_seconds, 0)::int,
           coalesce(r.calories, 0)::int,
           r.max_speed::double precision,
           case when (r.user_id = c.creator_id and c.creator_shares_routes)
                  or (r.user_id = c.opponent_id and c.opponent_shares_routes)
                then public.challenge_trim_route(r.route_points::jsonb, 0)
           end
      from public.runs r
     where r.user_id in (c.creator_id, c.opponent_id)
       and r.datecreated >= c.starts_at
       and r.datecreated < c.ends_at
     order by r.datecreated;
end;
$$;

revoke all on function public.challenge_display_name(uuid) from public, anon, authenticated;
revoke all on function public.challenge_standings(uuid) from public, anon;
revoke all on function public.challenge_summary(uuid) from public, anon;
grant execute on function public.challenge_standings(uuid) to authenticated;
grant execute on function public.challenge_summary(uuid) to authenticated;
