-- Run Together, part 4: shared routes are shown in full (no longer trimmed at the start and end).
-- Run this once in the Supabase SQL editor, after 20261121_run_together_end_early.sql.
--
-- Route sharing is still opt-in per runner, and routes are still only handed out once the
-- challenge has ended. challenge_trim_route(route, 0) keeps the whole route and only thins it
-- out to at most 300 points.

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
                then public.challenge_trim_route(r.route_points::jsonb, 0)
           end
      from public.runs r
      left join public.profiles pr on pr.id = r.user_id
     where r.user_id in (c.creator_id, c.opponent_id)
       and r.datecreated >= c.starts_at
       and r.datecreated < c.ends_at
     order by r.datecreated;
end;
$$;

revoke all on function public.challenge_summary(uuid) from public, anon;
grant execute on function public.challenge_summary(uuid) to authenticated;
