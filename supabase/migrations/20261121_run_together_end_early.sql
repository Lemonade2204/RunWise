-- Run Together, part 3: the host (whoever created the challenge) can end it early.
-- Run this once in the Supabase SQL editor, after 20261121_run_together_summary.sql.
--
-- Ending early finishes the challenge with the scores as they are: there's a winner and the
-- summary opens for both runners. (Leaving still cancels it with nobody winning.)

alter table public.challenges add column if not exists ended_early boolean not null default false;

create or replace function public.end_challenge_early(p_id uuid)
returns public.challenges
language plpgsql volatile security definer set search_path = public
as $$
declare
    c public.challenges;
begin
    select * into c from public.challenges where id = p_id for update;
    if not found or auth.uid() is distinct from c.creator_id then
        raise exception 'Only the host can end the challenge early';
    end if;
    if c.status <> 'active' or c.ends_at <= now() then
        raise exception 'This challenge isn''t running';
    end if;

    update public.challenges
       set ends_at = now(), ended_early = true
     where id = p_id
    returning * into c;
    return c;
end;
$$;

revoke all on function public.end_challenge_early(uuid) from public, anon;
grant execute on function public.end_challenge_early(uuid) to authenticated;
