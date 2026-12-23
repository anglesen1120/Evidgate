-- Why: a rebuild and a translation store their validated answer like the other generation actions, and the
-- cache's action check admitted only the first two.

set local lock_timeout = '5s';

alter table public.authoring_generation_cache
  drop constraint if exists authoring_generation_cache_action_check;

alter table public.authoring_generation_cache
  add constraint authoring_generation_cache_action_check
  check (action in ('checklist', 'test_case', 'rebuild', 'translate'));
