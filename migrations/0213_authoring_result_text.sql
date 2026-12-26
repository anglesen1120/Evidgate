-- 0213_authoring_result_text.sql
-- Why: a release summary and a first look at failed tests are written by a model from stored results. They are two
--   more actions of the generation pipeline, but their answer is text with citations, not drafts, so it gets its own
--   immutable row beside the generation.
-- What: the action and output kind checks of authoring_generation, its cache and the seed catalogue widen to
--   release_summary and failure_triage; such a generation is never accepted; public.authoring_result_text holds one
--   row per succeeded one, FORCE RLS, inserted while the generation runs and never updated by any role.

set local lock_timeout = '5s';

alter table public.authoring_generation
  drop constraint if exists authoring_generation_action_check;
alter table public.authoring_generation
  add constraint authoring_generation_action_check
  check (action in ('checklist', 'test_case', 'rebuild', 'translate', 'release_summary', 'failure_triage'));

alter table public.authoring_generation
  drop constraint if exists authoring_generation_output_kind_check;
alter table public.authoring_generation
  add constraint authoring_generation_output_kind_check
  check (output_kind in ('checklist', 'test_case', 'release_summary', 'failure_triage'));

-- A result text kind is both the action and the output kind of its run.
alter table public.authoring_generation
  drop constraint if exists authoring_generation_result_kind_check;
alter table public.authoring_generation
  add constraint authoring_generation_result_kind_check
  check (action = output_kind
    or (action not in ('release_summary', 'failure_triage')
      and output_kind not in ('release_summary', 'failure_triage')));

alter table public.authoring_generation
  drop constraint if exists authoring_generation_result_not_accepted_check;
alter table public.authoring_generation
  add constraint authoring_generation_result_not_accepted_check
  check (accepted_at is null or output_kind in ('checklist', 'test_case'));

alter table public.authoring_generation_cache
  drop constraint if exists authoring_generation_cache_action_check;
alter table public.authoring_generation_cache
  add constraint authoring_generation_cache_action_check
  check (action in ('checklist', 'test_case', 'rebuild', 'translate', 'release_summary', 'failure_triage'));

alter table public.role_prompt_template
  drop constraint if exists role_prompt_template_kind_check;
alter table public.role_prompt_template
  add constraint role_prompt_template_kind_check
  check (output_kind in ('checklist', 'test_case', 'release_summary', 'failure_triage'));

create table if not exists public.authoring_result_text (
  -- The generation the text answers.
  id uuid not null,
  org_id uuid not null,
  project_id uuid not null,
  output_kind text not null,
  -- The statements with the numbers of the facts each one cites.
  statements jsonb not null,
  -- The numbered facts the model was given, as sent: redacted and capped before this row is written.
  facts jsonb not null,
  created_at timestamptz not null default now(),
  constraint authoring_result_text_pkey primary key (id),
  constraint authoring_result_text_org_id_key unique (org_id, id),
  constraint authoring_result_text_generation_fk foreign key (org_id, project_id, id)
    references public.authoring_generation (org_id, project_id, id),
  constraint authoring_result_text_kind_check check (output_kind in ('release_summary', 'failure_triage')),
  constraint authoring_result_text_statements_check check (
    case when jsonb_typeof(statements) = 'array'
      then jsonb_array_length(statements) between 1 and 12 and octet_length(statements::text) <= 65536
      else false
    end),
  constraint authoring_result_text_facts_check check (
    jsonb_typeof(facts) = 'object' and octet_length(facts::text) <= 262144)
);

-- One guard for every role, the owner included.
create or replace function evidgate.authoring_result_text_guard() returns trigger
  language plpgsql
  set search_path = ''
  as $$
  begin
    if tg_op = 'DELETE' then
      if current_user <> 'evidgate_owner' then
        raise exception 'authoring_result_text_immutable: only the owner erasure path deletes a text (DELETE)'
          using errcode = '23514';
      end if;
      return old;
    end if;

    if tg_op = 'UPDATE' then
      raise exception 'authoring_result_text_immutable: a stored text never changes (UPDATE)'
        using errcode = '23514';
    end if;

    if not exists (
      select 1
        from public.authoring_generation g
       where g.org_id = new.org_id and g.project_id = new.project_id and g.id = new.id
         and g.output_kind = new.output_kind and g.state = 'running') then
      raise exception 'authoring_result_text_invalid: a text is stored while its run of that kind is running (INSERT)'
        using errcode = '23514';
    end if;

    return new;
  end
  $$;

revoke all on function evidgate.authoring_result_text_guard() from public;
grant execute on function evidgate.authoring_result_text_guard() to evidgate_app;

drop trigger if exists authoring_result_text_guard on public.authoring_result_text;
create trigger authoring_result_text_guard
  before insert or update or delete on public.authoring_result_text
  for each row execute function evidgate.authoring_result_text_guard();

alter table public.authoring_result_text enable row level security;
alter table public.authoring_result_text force row level security;

-- A connection scoped to one project (a project-scoped credential) sees that project only; an unset
-- project setting leaves the org as the sole boundary.
drop policy if exists authoring_result_text_app_tenant on public.authoring_result_text;
create policy authoring_result_text_app_tenant on public.authoring_result_text
  for all
  to evidgate_app
  using (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()))
  with check (org_id = evidgate.current_org_id()
    and (evidgate.current_project_id() is null or project_id = evidgate.current_project_id()));

drop policy if exists authoring_result_text_owner_backfill on public.authoring_result_text;
create policy authoring_result_text_owner_backfill on public.authoring_result_text
  for all
  to evidgate_owner
  using (true)
  with check (true);

-- 0001's default privileges give the app role full DML on a new table, so the revoke comes first. The text restates
-- customer test results: no operator or scheduler read.
revoke all on public.authoring_result_text from evidgate_app, evidgate_operator, evidgate_worker_sched;
grant select on public.authoring_result_text to evidgate_app;
grant insert (id, org_id, project_id, output_kind, statements, facts) on public.authoring_result_text to evidgate_app;

-- Version 1 of the guidance for the two result text kinds: one role and two locales each. `body` is the style
-- guidance; `profile_defaults` is the document a clone copies, and `content_hash` is `sha256:` over the RFC 8785
-- form of {"content": profile_defaults, "retired": false}. A changed text is a new seed version in a new migration.
create temporary table role_prompt_seed_0213 on commit drop as
select
  seed.id, seed.seed_code, seed.output_kind, seed.locale, seed.body,
  jsonb_build_object(
    'name', seed.name,
    'description', seed.description,
    'language', seed.locale,
    'style_instructions', seed.body,
    'allowed_output_kinds', jsonb_build_array(seed.output_kind)) as profile_defaults,
  seed.content_hash, seed.provenance
from (values
  ('01928f00-0213-7000-8000-000000000001'::uuid, 'pm', 'release_summary', 'en',
   'PM release summary',
   'A short plain reading of a release''s stored results for a product manager, with what is missing named.',
   'seed_code=pm; seed_version=1; kind=release_summary; locale=en; origin=original Evidgate wording, ideas only (memo PM-3, PM-4, PM-5); licence_disposition=no text copied; review=r2',
   'sha256:a507e28a5428d372dd1bbbc07c71471761ba3b5da9ae9a044894b41cadf29f5b',
$seed$Write for a product manager who decides what happens next and does not read test logs.
1. Start with what matters most: what failed, what is missing or incomplete, and which part of the product it concerns.
2. Use plain words. Name a component or a test as the facts name it, and do not explain internal mechanics.
3. Keep each statement to one point, short enough to read at a glance.
4. Say that something is not known when it is not known. A missing result is never good news.
5. Do not advise releasing or holding back.
6. Leave out praise, filler and repeated points.$seed$),
  ('01928f00-0213-7000-8000-000000000002'::uuid, 'pm', 'release_summary', 'vi',
   'Tóm tắt bản phát hành (PM)',
   'Bản đọc ngắn, dễ hiểu về kết quả đã lưu của một bản phát hành cho quản lý sản phẩm, nêu rõ phần còn thiếu.',
   'seed_code=pm; seed_version=1; kind=release_summary; locale=vi; origin=original Evidgate wording, ideas only (memo PM-3, PM-4, PM-5); licence_disposition=no text copied; review=r2',
   'sha256:d01264ed0e9365132110d09c9d40ae3e52eb11025463eda442e41dcf76ca3a69',
$seed$Viết cho quản lý sản phẩm, người quyết định bước tiếp theo và không đọc nhật ký kiểm thử.
1. Bắt đầu bằng điều quan trọng nhất: cái gì không đạt, cái gì còn thiếu hoặc chưa đầy đủ, và liên quan đến phần nào của sản phẩm.
2. Dùng từ ngữ dễ hiểu. Gọi thành phần hoặc bài kiểm thử đúng như dữ kiện ghi, không giải thích cơ chế bên trong.
3. Mỗi câu chỉ một ý, đủ ngắn để đọc lướt.
4. Điều chưa biết thì nói là chưa biết. Thiếu kết quả không bao giờ là tin tốt.
5. Không khuyên phát hành hay giữ lại.
6. Bỏ lời khen, câu đệm và ý lặp.$seed$),
  ('01928f00-0213-7000-8000-000000000003'::uuid, 'dev', 'failure_triage', 'en',
   'Developer first look at failures',
   'A first look at failed tests for a developer: what each failure points to and what to check next.',
   'seed_code=dev; seed_version=1; kind=failure_triage; locale=en; origin=original Evidgate wording, ideas only (memo DEV-3, DEV-5, DEV-6); licence_disposition=no text copied; review=r2',
   'sha256:02f8085972cbe1dab3854f4d2f4528ae58c9d01f9d2bc4e47a92eea312a34a7c',
$seed$Write for a developer who will open the code next.
1. Put failures with the same error text or the same likely cause into one observation, and cite each of them.
2. Quote an identifier or a message from the error text exactly when that helps to search for it.
3. Give one hypothesis for each observation and say what in the facts supports it.
4. Several attempts with a failure show that it can repeat; one attempt does not show whether it does.
5. Make the next check concrete: a log, a condition, a set of data or a step that reproduces the failure.
6. Choose unknown rather than guess, and never suggest weakening or skipping a test.$seed$),
  ('01928f00-0213-7000-8000-000000000004'::uuid, 'dev', 'failure_triage', 'vi',
   'Xem nhanh lỗi (lập trình viên)',
   'Lượt xem đầu tiên các bài kiểm thử lỗi cho lập trình viên: mỗi lỗi gợi ý điều gì và cần kiểm tra gì tiếp.',
   'seed_code=dev; seed_version=1; kind=failure_triage; locale=vi; origin=original Evidgate wording, ideas only (memo DEV-3, DEV-5, DEV-6); licence_disposition=no text copied; review=r2',
   'sha256:3786d6e37b39e8861ece15e1bd6a49111583fd6eca4cdffe65daab2eceaf0d17',
$seed$Viết cho lập trình viên sẽ mở mã nguồn ngay sau đó.
1. Gộp các lỗi có cùng nội dung báo lỗi hoặc cùng nguyên nhân nhiều khả năng vào một nhận xét, và dẫn từng dữ kiện.
2. Khi giúp ích cho việc tìm kiếm, trích đúng nguyên văn tên định danh hoặc thông báo trong nội dung lỗi.
3. Mỗi nhận xét nêu một giả thuyết và nói dữ kiện nào ủng hộ nó.
4. Nhiều lần chạy đều lỗi cho thấy lỗi có thể lặp lại; chỉ một lần chạy thì chưa cho biết điều đó.
5. Nêu bước kiểm tra tiếp theo cụ thể: một nhật ký, một điều kiện, một bộ dữ liệu hoặc một bước tái hiện lỗi.
6. Chưa rõ thì chọn chưa rõ thay vì đoán, và không bao giờ đề xuất làm yếu hay tắt bài kiểm thử.$seed$)
) as seed (id, seed_code, output_kind, locale, name, description, provenance, content_hash, body);

insert into public.role_prompt_template
  (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
select id, seed_code, 1, output_kind, locale, body, profile_defaults, content_hash, provenance
from role_prompt_seed_0213
on conflict (seed_code, seed_version, output_kind, locale) do nothing;

do $$
begin
  if (
    select count(*)
    from public.role_prompt_template as installed
    join role_prompt_seed_0213 as expected
      on installed.seed_code = expected.seed_code
      and installed.seed_version = 1
      and installed.output_kind = expected.output_kind
      and installed.locale = expected.locale
    where installed.body = expected.body
      and installed.profile_defaults = expected.profile_defaults
      and installed.content_hash = expected.content_hash
      and installed.provenance = expected.provenance
  ) <> 4 then
    raise exception 'the result text seeds are not installed as written';
  end if;
end
$$;
