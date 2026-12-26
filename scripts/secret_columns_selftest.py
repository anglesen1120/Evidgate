"""Seeded migrations that prove `secret_columns_lint.py` rejects what it must, and accepts the rest.

Run with `scripts/secret_columns_lint.py --self-test`. Every case is a small migration set and
allow-list with the findings it must produce; a clean case (no finding) is the positive control of
the refusals beside it.
"""
from __future__ import annotations

import sys

from secret_columns_lint import OPEN_KIND, PLAINTEXT_OPEN_COLUMNS, lint, open_warnings, parse_allow

KEY_XML = "public.data_protection_key.key_xml"
RING = "create table public.data_protection_key (id uuid, key_xml text not null);"
TOKEN = "create table public.t (id uuid, token_hmac bytea not null);"
TOKEN_OK = "public.t.token_hmac\thash\tdigest of the token\n"


def open_entry(key: str, receiver: str = "key-ring encryption task") -> str:
    return f"{key}\t{OPEN_KIND}\tstored in the clear\t{receiver}\n"


# name -> (migration files, allow-list, expected {(subject, rule)})
Case = tuple[dict[str, str], str, set[tuple[str, str]]]


def one(sql: str, allow: str, *expected: tuple[str, str]) -> Case:
    return {"0001.sql": sql}, allow, set(expected)


CASES: dict[str, Case] = {
    "allowed_column_is_clean": one(TOKEN, TOKEN_OK),
    "new_secret_column_is_refused": one(
        TOKEN + "alter table public.t add column api_secret_value text;",
        TOKEN_OK,
        ("public.t.api_secret_value", "secret_column"),
    ),
    "added_then_dropped_column_is_clean": (
        {"0001.sql": TOKEN + "alter table public.t add column api_secret_value text;",
         "0002.sql": "alter table public.t drop column if exists api_secret_value;"},
        TOKEN_OK,
        set(),
    ),
    "renamed_column_is_judged_by_its_new_name": one(
        TOKEN + "alter table public.t add column note text; alter table public.t rename column note to password_text;",
        TOKEN_OK,
        ("public.t.password_text", "secret_column"),
    ),
    "renamed_away_column_is_clean": one(
        TOKEN + "alter table public.t add column passwd text; alter table public.t rename column passwd to note;",
        TOKEN_OK,
    ),
    "renamed_table_is_judged_by_its_new_name": one(
        TOKEN + "alter table public.t rename to u;",
        TOKEN_OK,
        ("public.u.token_hmac", "secret_column"),
        ("public.t.token_hmac", "stale_entry"),
    ),
    "moved_table_is_judged_in_its_new_schema": one(
        TOKEN + "alter table public.t set schema other;",
        "other.t.token_hmac\thash\tdigest\n",
    ),
    "dropped_table_is_clean": one(TOKEN + "create table public.u (pepper text); drop table if exists public.u cascade;", TOKEN_OK),
    "table_in_do_block_is_seen": one(
        TOKEN + "do $$ begin create table if not exists public.u (id uuid, credential text); end $$;",
        TOKEN_OK,
        ("public.u.credential", "secret_column"),
    ),
    "temporary_table_is_not_part_of_the_schema": one(
        TOKEN + "create temporary table scratch on commit drop as select 1; create temp table s2 (secret text);",
        TOKEN_OK,
    ),
    "unreadable_create_table_is_refused": one(
        TOKEN + "create table public.u as select 1 as secret;", TOKEN_OK, ("-", "unresolved_sql")
    ),
    "function_parameters_and_returned_columns_are_not_columns": one(
        TOKEN + "create function public.f(p_secret text) returns table (access_token text) language sql as $$ select p_secret $$;",
        TOKEN_OK,
    ),
    "table_constraints_are_not_columns": one(
        TOKEN + "alter table public.t add unique(token_hmac, id), add constraint t_key check (id is not null);"
        "create table public.k (id uuid, primary key (id), constraint secret_c unique (id), unique(id));",
        TOKEN_OK,
    ),
    "name_is_read_case_insensitively": one(
        TOKEN + 'alter table public.t add column "ApiSecret" text;', TOKEN_OK, ("public.t.apisecret", "secret_column")
    ),
    # Exact match only: both containment directions, and the same column name elsewhere.
    "column_containing_an_allowed_name_is_refused": one(
        TOKEN + "alter table public.t add column token_hmac_plain text;",
        TOKEN_OK,
        ("public.t.token_hmac_plain", "secret_column"),
    ),
    "column_contained_in_an_allowed_name_is_refused": one(
        TOKEN + "alter table public.t add column token text;", TOKEN_OK, ("public.t.token", "secret_column")
    ),
    "same_column_name_in_another_table_is_refused": one(
        TOKEN + "create table public.tt (token_hmac bytea);", TOKEN_OK, ("public.tt.token_hmac", "secret_column")
    ),
    "same_names_allowed_each_in_full_are_clean": one(
        TOKEN + "alter table public.t add column token text; alter table public.t add column token_hmac_plain text;"
        "create table public.tt (token_hmac bytea);",
        TOKEN_OK + "public.t.token\tpublic\tr\npublic.t.token_hmac_plain\tpublic\tr\npublic.tt.token_hmac\thash\tr\n",
    ),
    "stale_entry_is_refused": one(TOKEN, TOKEN_OK + "public.t.gone_secret\thash\tr\n", ("public.t.gone_secret", "stale_entry")),
    "entry_for_a_column_not_named_like_a_secret_is_stale": one(
        TOKEN, TOKEN_OK + "public.t.id\tpublic\tr\n", ("public.t.id", "stale_entry")
    ),
    "unknown_kind_is_refused": one(
        TOKEN, "public.t.token_hmac\tplaintext\tr\n",
        ("public.t.token_hmac", "unknown_kind"), ("public.t.token_hmac", "secret_column"),
    ),
    "duplicate_entry_is_refused": one(TOKEN, TOKEN_OK + TOKEN_OK, ("public.t.token_hmac", "duplicate_entry")),
    "empty_reason_is_refused": one(
        TOKEN, "public.t.token_hmac\thash\t \n",
        ("public.t.token_hmac", "empty_reason"), ("public.t.token_hmac", "secret_column"),
    ),
    "pattern_entry_is_refused": one(
        TOKEN, "public.t.token_*\thash\tr\n",
        ("public.t.token_*", "bad_entry"), ("public.t.token_hmac", "secret_column"),
    ),
    "further_secret_words_are_refused": one(
        TOKEN + "alter table public.t add passphrase text, add salt bytea, add db_pwd text, add bearer text;",
        TOKEN_OK,
        *((f"public.t.{column}", "secret_column") for column in ("passphrase", "salt", "db_pwd", "bearer")),
    ),
    "create_table_like_is_refused": one(
        TOKEN + "create table public.u (like public.t including all);", TOKEN_OK, ("-", "unresolved_sql")
    ),
    "inherits_is_refused": one(
        TOKEN + "create table public.u (id uuid) inherits (public.t);", TOKEN_OK, ("-", "unresolved_sql")
    ),
    "foreign_table_is_refused": one(
        TOKEN + "create foreign table public.u (api_secret text) server s;", TOKEN_OK, ("-", "unresolved_sql")
    ),
    "select_into_table_is_refused": one(
        TOKEN + "select 'x' as api_secret into public.u;", TOKEN_OK, ("-", "unresolved_sql")
    ),
    "materialized_view_is_refused": one(
        TOKEN + "create materialized view public.u as select 'x' as api_secret;", TOKEN_OK, ("-", "unresolved_sql")
    ),
    "composite_type_is_refused": one(
        TOKEN + "create type public.cred as (user_name text, password text);", TOKEN_OK, ("-", "unresolved_sql")
    ),
    "secret_column_added_by_a_routine_body_is_refused": one(
        TOKEN + "create function public.f() returns void language plpgsql as $$ begin "
        "alter table public.t add column api_secret text; end $$; select public.f();",
        TOKEN_OK,
        ("-", "unresolved_sql"),
    ),
    "like_table_in_a_routine_body_is_refused": one(
        TOKEN + "create function public.f() returns void language plpgsql as $$ begin "
        "create table public.z (like public.t); end $$;",
        TOKEN_OK,
        ("-", "unresolved_sql"),
    ),
    "create_table_as_in_a_routine_body_is_refused": one(
        TOKEN + "create function public.f() returns void language plpgsql as $$ begin "
        "create table public.z as select 1 as api_secret; end $$;",
        TOKEN_OK,
        ("-", "unresolved_sql"),
    ),
    "built_ddl_in_a_routine_body_is_refused": one(
        TOKEN + "create function public.f() returns void language plpgsql as $$ begin "
        "execute format('alter table public.t add column api_secret text'); end $$;",
        TOKEN_OK,
        ("-", "unresolved_sql"),
    ),
    "statements_that_add_no_unseen_column_are_clean": one(
        TOKEN + "insert into public.t (id) select gen_random_uuid(); create type public.e as enum ('a');"
        "with x as (select 1) insert into public.t (id) select gen_random_uuid() from x;"
        "create function public.f() returns void language plpgsql as $$ declare v uuid; begin "
        "select id into v from public.t; alter table public.t add column note text; "
        "create temporary table scratch (like public.t) on commit drop; end $$;",
        TOKEN_OK,
    ),
    "no_tables_is_refused": one("select 1;", "", ("-", "no_tables")),
    "named_open_column_is_accepted": one(RING, open_entry(KEY_XML)),
    "open_entry_for_a_second_column_is_refused": one(
        RING + "alter table public.data_protection_key add column private_key text;",
        open_entry(KEY_XML) + open_entry("public.data_protection_key.private_key"),
        ("public.data_protection_key.private_key", "open_not_permitted"),
        ("public.data_protection_key.private_key", "secret_column"),
    ),
    "open_entry_without_receiver_is_refused": one(
        RING, open_entry(KEY_XML, " "), (KEY_XML, "empty_receiver"), (KEY_XML, "secret_column")
    ),
}


def failures() -> list[str]:
    failed = []
    for name, (files, allow, expected) in CASES.items():
        found = {(finding.subject, finding.rule) for finding in lint(files, allow)}
        if found != expected:
            failed.append(f"{name}: expected {sorted(expected)}, found {sorted(found)}")
    # A second plaintext column cannot be admitted by growing the closed set unnoticed.
    if PLAINTEXT_OPEN_COLUMNS != {KEY_XML}:
        failed.append(f"open_set_is_one_column: PLAINTEXT_OPEN_COLUMNS is {sorted(PLAINTEXT_OPEN_COLUMNS)}")
    if len(open_warnings(parse_allow(open_entry(KEY_XML))[0])) != 1 or open_warnings(parse_allow(TOKEN_OK)[0]):
        failed.append("open_entry_warns: one warning for the open entry, none for a kind")
    return failed


def run() -> int:
    failed = failures()
    for line in failed:
        print(f"check-no-secret-values self-test FAILED {line}", file=sys.stderr)
    if not failed:
        print(f"check-no-secret-values: self-test passed ({len(CASES)} seeded cases)")
    return 1 if failed else 0
