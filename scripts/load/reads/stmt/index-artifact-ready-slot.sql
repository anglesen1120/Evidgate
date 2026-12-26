-- source: migrations/0113_artifact_ready_slot_index.sql:37-39
-- params: 
create index if not exists artifact_run_slot_ready_idx
  on public.artifact (org_id, run_id, execution_key, attempt_no)
  where state = 'ready';
