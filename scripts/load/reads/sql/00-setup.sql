-- Seed helpers, in their own schema of the scratch database. All text is synthetic.
set client_min_messages = warning;
create schema if not exists reads;

create or replace function reads.id(tag text) returns uuid
  language sql immutable as $$ select md5(tag)::uuid $$;

create or replace function reads.sha(tag text) returns text
  language sql immutable as $$ select 'sha256:' || encode(sha256(convert_to(tag, 'UTF8')), 'hex') $$;

create or replace function reads.tenant(tag text) returns void language sql as $$
  insert into public.organization (id, name, slug)
  values (reads.id('org-' || tag), 'load ' || tag, 'load-' || tag);
  insert into public.project (id, org_id, name, slug, case_prefix)
  values (reads.id('project-' || tag), reads.id('org-' || tag), 'load ' || tag, 'load-' || tag,
          'P' || upper(substr(md5(tag), 1, 6)));
$$;

-- Waiting tasks of four synthetic organisations, oldest first, spread over two task types.
create or replace function reads.tasks(queue text, type_prefix text, total int) returns void language sql as $$
  insert into public.task
    (id, org_id, queue, task_type, payload, idempotency_key, state, attempts, max_attempts, available_at)
  select uuidv7(), reads.id('org-t' || g % 4), queue, type_prefix || (g % 2 + 1), '{}',
         queue || '-' || type_prefix || g, 'queued', 0, 8, now() - interval '1 hour' + g * interval '1 millisecond'
    from generate_series(1, total) as g
$$;
