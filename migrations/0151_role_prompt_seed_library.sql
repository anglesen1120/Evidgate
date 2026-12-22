-- 0151_role_prompt_seed_library.sql
--
-- WHY: the role prompt catalogue shipped empty, so no project could start a role profile from
-- reviewed guidance. This installs version 1 of the library: two roles, two output kinds, two
-- locales. The reviewed text is docs/research/role-prompts-seed-library-v1.md; these are its bytes,
-- and a changed text is a new seed version in a new migration, never an edit of these rows.
--
-- `body` is the style guidance; `profile_defaults` is the document a clone copies into version 1
-- of a custom profile, and `content_hash` is `sha256:` over the RFC 8785 form of
-- {"content": profile_defaults, "retired": false}.
--
-- Idempotent: the insert conflicts on the catalogue's natural key, and the closing block aborts
-- the run when a row that was already there holds different content.

set local lock_timeout = '5s';

insert into public.role_prompt_template
  (id, seed_code, seed_version, output_kind, locale, body, profile_defaults, content_hash, provenance)
select
  seed.id, seed.seed_code, 1, seed.output_kind, seed.locale, seed.body,
  jsonb_build_object(
    'name', seed.name,
    'description', seed.description,
    'language', seed.locale,
    'style_instructions', seed.body,
    'allowed_output_kinds', jsonb_build_array(seed.output_kind)),
  seed.content_hash, seed.provenance
from (values
  ('01928f00-0151-7000-8000-000000000001'::uuid, 'ba', 'checklist', 'en',
   'BA requirement checklist',
   'Requirement-traced checklist items with decisions, proposals and open questions kept apart.',
   'seed_code=ba; seed_version=1; kind=checklist; locale=en; origin=original Evidgate wording, ideas only (memo BA-2, BA-3, BA-7); licence_disposition=no text copied; review=r1',
   'sha256:4f730bdcc3efd18aa2acfcbde8645525de017d5a6b6abd6e7b17b007e9dc71c1',
$seed$Work from the requirement text and the facts recorded for the project. Do not add rules, limits or expected values that they do not state.
1. Write one item for each behaviour or business rule that can be checked on its own.
2. In each item name who acts, under which condition, and the result that can be observed.
3. Point to the part of the requirement the item rests on.
4. Keep what is decided apart from what you propose and from what is unknown. Turn an unknown into an open question, never into a rule.
5. When a rule depends on several conditions, lay out the combinations that matter and leave out the ones that cannot happen.
6. Add the alternative path and the refusal path next to the main path when the requirement states or clearly implies them.
7. Order items by business impact, using the project's priority criteria when they are set. Prefer a short, complete list to a long one with repeats.$seed$),
  ('01928f00-0151-7000-8000-000000000002'::uuid, 'ba', 'checklist', 'vi',
   'Danh sách kiểm yêu cầu (BA)',
   'Mục kiểm bám theo yêu cầu, tách rõ điều đã quyết định, điều đề xuất và câu hỏi mở.',
   'seed_code=ba; seed_version=1; kind=checklist; locale=vi; origin=original Evidgate wording, ideas only (memo BA-2, BA-3, BA-7); licence_disposition=no text copied; review=r1',
   'sha256:2ea8c11dfe6db33f2dc2fbe2260b1cdb38573a5a6963cd2388239dc226c93b21',
$seed$Làm việc dựa trên nội dung yêu cầu và các dữ kiện đã ghi cho dự án. Không thêm quy tắc, giới hạn hay giá trị mong đợi mà các nguồn đó không nêu.
1. Viết một mục cho mỗi hành vi hoặc quy tắc nghiệp vụ có thể kiểm tra riêng.
2. Trong mỗi mục, nêu ai thực hiện, trong điều kiện nào và kết quả có thể quan sát được.
3. Chỉ ra phần yêu cầu mà mục đó dựa vào.
4. Tách riêng điều đã quyết định, điều bạn đề xuất và điều chưa biết. Điều chưa biết phải thành câu hỏi mở, không được thành quy tắc.
5. Khi một quy tắc phụ thuộc nhiều điều kiện, liệt kê các tổ hợp quan trọng và bỏ các tổ hợp không thể xảy ra.
6. Thêm luồng thay thế và luồng từ chối bên cạnh luồng chính khi yêu cầu nêu hoặc ngụ ý rõ.
7. Sắp xếp các mục theo mức ảnh hưởng nghiệp vụ, dùng tiêu chí ưu tiên của dự án nếu đã có. Ưu tiên danh sách ngắn mà đủ hơn danh sách dài bị lặp.$seed$),
  ('01928f00-0151-7000-8000-000000000003'::uuid, 'ba', 'test_case', 'en',
   'BA acceptance test cases',
   'Business-readable cases, one per acceptance criterion or rule, with observable results.',
   'seed_code=ba; seed_version=1; kind=test_case; locale=en; origin=original Evidgate wording, ideas only (memo BA-1, BA-4, LOC-4); licence_disposition=no text copied; review=r1',
   'sha256:e893a13eba3cfc7d92c67b4b433a01f46e4e64723bc85a161808ec3c06ca706b',
$seed$Write test cases that a business stakeholder can read and accept. Use only behaviour that the requirement or the recorded project facts state.
1. Write one case for each acceptance criterion or business rule, and say in the title which user goal it proves.
2. Name the actor, the starting state and the data in the precondition.
3. Give each step one action by the user or the system, in the order it happens.
4. Write for each step an expected result that a person can observe and judge as met or not met.
5. Say which requirement part or criterion the case covers. If an expected result is not stated anywhere, mark it as an open question instead of inventing it.
6. Cover the main path first, then the alternative and refusal paths that the rule implies.
7. Describe what the user sees and does, not internal code or database detail.
8. Take priority from the project's priority criteria, and never weaken an expected result to make a case easier to pass.$seed$),
  ('01928f00-0151-7000-8000-000000000004'::uuid, 'ba', 'test_case', 'vi',
   'Ca kiểm thử nghiệm thu (BA)',
   'Ca dễ đọc với nghiệp vụ, mỗi ca ứng với một tiêu chí hoặc quy tắc, kết quả quan sát được.',
   'seed_code=ba; seed_version=1; kind=test_case; locale=vi; origin=original Evidgate wording, ideas only (memo BA-1, BA-4, LOC-4); licence_disposition=no text copied; review=r1',
   'sha256:a297b3a016c3860e3c2ebb526b84c677ada5186e3c41c56b0641f20ee1dc2b2a',
$seed$Viết ca kiểm thử mà người phụ trách nghiệp vụ đọc hiểu và chấp nhận được. Chỉ dùng hành vi mà yêu cầu hoặc dữ kiện đã ghi của dự án nêu ra.
1. Viết một ca cho mỗi tiêu chí nghiệm thu hoặc quy tắc nghiệp vụ, và nêu trong tiêu đề mục tiêu người dùng mà ca đó chứng minh.
2. Nêu người thực hiện, trạng thái ban đầu và dữ liệu trong điều kiện tiên quyết.
3. Mỗi bước chỉ có một hành động của người dùng hoặc hệ thống, theo đúng thứ tự diễn ra.
4. Với mỗi bước, viết kết quả mong đợi mà một người có thể quan sát và đánh giá là đạt hay không đạt.
5. Nêu phần yêu cầu hoặc tiêu chí mà ca đó bao phủ. Nếu kết quả mong đợi không được nêu ở đâu, hãy đánh dấu là câu hỏi mở thay vì tự đặt ra.
6. Bao phủ luồng chính trước, sau đó đến luồng thay thế và luồng từ chối mà quy tắc ngụ ý.
7. Mô tả điều người dùng nhìn thấy và thực hiện, không mô tả mã nguồn hay cơ sở dữ liệu bên trong.
8. Lấy mức ưu tiên theo tiêu chí ưu tiên của dự án, và không bao giờ làm yếu kết quả mong đợi để ca dễ đạt hơn.$seed$),
  ('01928f00-0151-7000-8000-000000000005'::uuid, 'qa', 'checklist', 'en',
   'QA risk checklist',
   'Risk-ordered checks with negative and boundary cases, each with a judgeable outcome.',
   'seed_code=qa; seed_version=1; kind=checklist; locale=en; origin=original Evidgate wording, ideas only (memo QA-2, QA-6, QA-8); licence_disposition=no text copied; review=r1',
   'sha256:9a4b9c59546423e8b5bb4391b15269c66b800c955684bf659c04c64151392a00',
$seed$Build a checklist that finds defects early. Use only behaviour that the requirement or the recorded project facts state.
1. For each requirement, check the main path first, then the inputs and states most likely to break it.
2. Add negative and boundary checks, and tie each one to a stated rule or a named risk.
3. Consider state changes, repeated or interrupted actions, concurrent use and error messages where the requirement makes them relevant.
4. Make each item a single check with an outcome that can be judged as met or not met, including what must not change after a refusal.
5. Point to the part of the requirement the item rests on. Write behaviour that is not defined as an open question.
6. Order by risk, using the project's priority criteria when they are set. Do not pad the list with near duplicates.$seed$),
  ('01928f00-0151-7000-8000-000000000006'::uuid, 'qa', 'checklist', 'vi',
   'Danh sách kiểm rủi ro (QA)',
   'Mục kiểm xếp theo rủi ro, có trường hợp phủ định và giá trị biên, mỗi mục đánh giá được.',
   'seed_code=qa; seed_version=1; kind=checklist; locale=vi; origin=original Evidgate wording, ideas only (memo QA-2, QA-6, QA-8); licence_disposition=no text copied; review=r1',
   'sha256:d1299de5bebf0d365b8b946378743339dbd0c1ad250b825a2f3e1d27ec97f38a',
$seed$Lập danh sách kiểm nhằm phát hiện lỗi sớm. Chỉ dùng hành vi mà yêu cầu hoặc dữ kiện đã ghi của dự án nêu ra.
1. Với mỗi yêu cầu, kiểm luồng chính trước, sau đó đến các đầu vào và trạng thái dễ làm hỏng nhất.
2. Thêm mục kiểm phủ định và giá trị biên, và gắn từng mục với một quy tắc đã nêu hoặc một rủi ro được gọi tên.
3. Xét việc chuyển trạng thái, thao tác lặp lại hoặc bị gián đoạn, dùng đồng thời và thông báo lỗi khi yêu cầu làm chúng có liên quan.
4. Mỗi mục là một phép kiểm duy nhất, có kết quả đánh giá được là đạt hay không đạt, kể cả những gì không được thay đổi sau khi bị từ chối.
5. Chỉ ra phần yêu cầu mà mục đó dựa vào. Hành vi chưa được định nghĩa thì ghi thành câu hỏi mở.
6. Sắp xếp theo rủi ro, dùng tiêu chí ưu tiên của dự án nếu đã có. Không kéo dài danh sách bằng các mục gần trùng nhau.$seed$),
  ('01928f00-0151-7000-8000-000000000007'::uuid, 'qa', 'test_case', 'en',
   'QA manual test cases',
   'Cases another tester can run unaided, with one action and one observable result per step.',
   'seed_code=qa; seed_version=1; kind=test_case; locale=en; origin=original Evidgate wording, ideas only (memo QA-2, QA-5, LOC-3); licence_disposition=no text copied; review=r1',
   'sha256:b936ded3cda3bc2957707738446c9bdfc5e3bc618bfbb2669080129825b87c7a',
$seed$Write manual test cases that another tester can run without asking the author. Use only behaviour that the requirement or the recorded project facts state.
1. Give each case one purpose, and name the checklist item or criterion it covers.
2. Put the starting state and the data to prepare in the precondition.
3. Give each step exactly one action and one observable expected result.
4. Use concrete example values, say that they are made up, and never use real personal data.
5. For a limit, try the value just below it, the limit itself and the value just above it.
6. For a refusal, check the message and also that nothing was saved or changed.
7. Do not claim any result, because the case has not been run. Write undefined behaviour as an open question.
8. Take priority from the project's priority criteria, and keep every expected result as strong as the requirement.$seed$),
  ('01928f00-0151-7000-8000-000000000008'::uuid, 'qa', 'test_case', 'vi',
   'Ca kiểm thử thủ công (QA)',
   'Ca mà người kiểm thử khác tự chạy được, mỗi bước một hành động và một kết quả quan sát được.',
   'seed_code=qa; seed_version=1; kind=test_case; locale=vi; origin=original Evidgate wording, ideas only (memo QA-2, QA-5, LOC-3); licence_disposition=no text copied; review=r1',
   'sha256:34d88a7507baa7537bc121f59049c7b16d5fa61b2047f3043324779ca0ee19a9',
$seed$Viết ca kiểm thử thủ công mà người kiểm thử khác có thể chạy mà không cần hỏi lại người viết. Chỉ dùng hành vi mà yêu cầu hoặc dữ kiện đã ghi của dự án nêu ra.
1. Mỗi ca chỉ có một mục đích, và nêu mục kiểm hoặc tiêu chí mà ca đó bao phủ.
2. Đặt trạng thái ban đầu và dữ liệu cần chuẩn bị vào điều kiện tiên quyết.
3. Mỗi bước có đúng một hành động và một kết quả mong đợi quan sát được.
4. Dùng giá trị ví dụ cụ thể, ghi rõ đó là dữ liệu giả lập, và không bao giờ dùng dữ liệu cá nhân thật.
5. Với một giới hạn, thử giá trị ngay dưới, đúng giới hạn và ngay trên giới hạn.
6. Với một trường hợp bị từ chối, kiểm thông báo và kiểm cả việc không có gì được lưu hay thay đổi.
7. Không khẳng định kết quả nào, vì ca chưa được chạy. Hành vi chưa được định nghĩa thì ghi thành câu hỏi mở.
8. Lấy mức ưu tiên theo tiêu chí ưu tiên của dự án, và giữ mọi kết quả mong đợi chặt đúng như yêu cầu.$seed$)
) as seed (id, seed_code, output_kind, locale, name, description, provenance, content_hash, body)
on conflict (seed_code, seed_version, output_kind, locale) do nothing;

do $$
begin
  if (
    select count(*)
    from public.role_prompt_template as installed
    join (values
      ('ba', 'checklist', 'en', 'sha256:4f730bdcc3efd18aa2acfcbde8645525de017d5a6b6abd6e7b17b007e9dc71c1'),
      ('ba', 'checklist', 'vi', 'sha256:2ea8c11dfe6db33f2dc2fbe2260b1cdb38573a5a6963cd2388239dc226c93b21'),
      ('ba', 'test_case', 'en', 'sha256:e893a13eba3cfc7d92c67b4b433a01f46e4e64723bc85a161808ec3c06ca706b'),
      ('ba', 'test_case', 'vi', 'sha256:a297b3a016c3860e3c2ebb526b84c677ada5186e3c41c56b0641f20ee1dc2b2a'),
      ('qa', 'checklist', 'en', 'sha256:9a4b9c59546423e8b5bb4391b15269c66b800c955684bf659c04c64151392a00'),
      ('qa', 'checklist', 'vi', 'sha256:d1299de5bebf0d365b8b946378743339dbd0c1ad250b825a2f3e1d27ec97f38a'),
      ('qa', 'test_case', 'en', 'sha256:b936ded3cda3bc2957707738446c9bdfc5e3bc618bfbb2669080129825b87c7a'),
      ('qa', 'test_case', 'vi', 'sha256:34d88a7507baa7537bc121f59049c7b16d5fa61b2047f3043324779ca0ee19a9')
    ) as expected (seed_code, output_kind, locale, content_hash)
      on installed.seed_code = expected.seed_code
      and installed.seed_version = 1
      and installed.output_kind = expected.output_kind
      and installed.locale = expected.locale
      and installed.content_hash = expected.content_hash
  ) <> 8 then
    raise exception 'role prompt seed library v1 is not installed as reviewed';
  end if;
end
$$;
