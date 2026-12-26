-- source: src/BuildingBlocks/Persistence/Tasks/TaskQueueSql.cs:190-237
-- params: visibility_timeout:integer queue:text task_types:text[] batch_size:integer
with claimed as (
  update public.task
     set state = 'active',
         locked_until = now() + make_interval(secs => @visibility_timeout),
         attempts = attempts + 1
   where id in (
           select id
             from public.task
            where queue = @queue
              and task_type = any(@task_types)
              and state in ('queued', 'retry')
              and attempts < max_attempts
              and available_at <= now()
            order by available_at
            limit @batch_size
              for update skip locked)
   returning id,
             org_id,
             queue,
             task_type,
             payload::text as payload,
             idempotency_key,
             schedule_name,
             fire_at,
             state,
             attempts,
             max_attempts,
             available_at,
             locked_until,
             version)
select id as "Id",
       org_id as "OrgId",
       queue as "Queue",
       task_type as "TaskType",
       payload as "Payload",
       idempotency_key as "IdempotencyKey",
       schedule_name as "ScheduleName",
       fire_at as "FireAt",
       state as "State",
       attempts as "Attempts",
       max_attempts as "MaxAttempts",
       available_at as "AvailableAt",
       locked_until as "LockedUntil",
       version as "Version"
  from claimed
 order by available_at, id
