-- 0190_orchestration_run_origin.sql
-- Why: script stability counts only runs a CI pipeline declared as its own, so a run records where its caller says it
--   came from. The value is caller-declared and nothing may read it as verified.
-- What: public.run.origin, `ci` | `local` | `unknown` (the value of every row that names none, including all rows
--   written before this file), and public.forbid_run_identity_update() extended so it never changes after insert.
-- Order: after 0037, whose trigger function this file replaces.
-- Lock: adding a column with a constant default rewrites nothing; the check scans public.run under ACCESS EXCLUSIVE,
--   the same lock the column takes; lock_timeout 5 s stops a deploy that queues behind a writer.
-- Rollback: forward-only; the column can stay unused.
set local lock_timeout = '5s';

alter table public.run add column if not exists origin text not null default 'unknown';

alter table public.run
  drop constraint if exists run_origin_check,
  add constraint run_origin_check check (origin in ('ci', 'local', 'unknown'));

create or replace function public.forbid_run_identity_update() returns trigger
  language plpgsql
  as $$
  begin
    if (new.ref_kind, new.ref_name, new.pr_number, new.head_sha, new.base_sha,
        new.trigger_event, new.is_fork, new.unverified_ref, new.origin)
       is distinct from
       (old.ref_kind, old.ref_name, old.pr_number, old.head_sha, old.base_sha,
        old.trigger_event, old.is_fork, old.unverified_ref, old.origin) then
      raise exception 'run_identity_immutable: a run''s identity columns (ref_kind, ref_name, pr_number, head_sha, base_sha, trigger_event, is_fork, unverified_ref, origin) never change; a re-run attempt creates a new run';
    end if;

    return new;
  end
  $$;
