#!/usr/bin/env python3
"""No column that can hold a secret value: the resulting column set of `migrations/*.sql`.

The migrations are replayed in file order (create, alter table add/drop/rename column, rename,
move or drop a table, tables created inside a `do` body), so a column added and dropped later is
not part of the result. Every resulting column whose name says it may hold a secret (secret,
token, password, key, pepper, salt, hmac, cookie and the rest of `SECRET_WORDS`) must be named in
`scripts/secret-columns-allow.txt`, one line per `schema.table.column`:

    schema.table.column<TAB>kind<TAB>reason

`kind` says what the column holds instead of a value: `reference` (a pointer the owner of the
secret resolves), `hash` (a one-way digest or MAC), `ciphertext` (an encrypted value, key held
elsewhere), `version` (a key or rotation counter), `public` (public by design: a public key, an
idempotency or lookup key). Entries match the full `schema.table.column` exactly, never a part
of it.

A column that holds a plaintext secret is a defect to fix, not a line to add. The columns named
in `PLAINTEXT_OPEN_COLUMNS` are the known, unfixed ones; only they may be listed as

    schema.table.column<TAB>plaintext-open<TAB>reason<TAB>receiver

and each run prints a warning for every such line, so the defect cannot read as clean.

DDL that can add a column the replay does not see (`like`, `inherits`, foreign table,
materialized view, composite type, `select into`, and in a function body also a secret-named column,
`create table as` or DDL built by `format`) is a finding, not a pass.

Exit 1 lists every finding. `--self-test` runs seeded migrations through the same functions.
"""
from __future__ import annotations

import argparse
import re
import sys
from collections import Counter
from dataclasses import dataclass
from pathlib import Path

# The statement splitter and name helpers are the ones `check-rls.py` replays migrations with; the
# path insert covers a caller that loads this file by path.
sys.path.insert(0, str(Path(__file__).resolve().parent))
from review_blockers.sql import quoted_end  # noqa: E402
from rls_embedded_sql import _escape_prefixed, blank, execution_order  # noqa: E402
from rls_names import TABLE_NAME, Finding, ident, qualified, strip_comments  # noqa: E402
from rls_policy_lint import TABLE  # noqa: E402

ROOT = Path(__file__).resolve().parent.parent
KINDS = ("reference", "hash", "ciphertext", "version", "public")
OPEN_KIND = "plaintext-open"
# Closed on purpose: growing it is a code change a reviewer sees, not one more allow-list line.
# The Data Protection ring is stored as the framework writes it, with no key-encryption key.
PLAINTEXT_OPEN_COLUMNS = frozenset({"public.data_protection_key.key_xml"})
# Matched anywhere in a column name. `auth`, `pin`, `cert` and `seed` are left out: they sit inside
# `author_…`, `pinned_…` and the prompt seed columns.
SECRET_WORDS = (
    "secret", "token", "password", "passwd", "passphrase", "pwd", "key", "pepper", "salt", "credential",
    "private", "cipher", "bearer", "cookie", "hmac", "verifier", "otp", "psk", "mnemonic", "connstr",
    "connection_string", "dsn",
)
CONSTRAINT_START = re.compile(r"^(?:constraint|primary|unique|check|foreign|exclude|like)\b", re.I)
IF_NOT_EXISTS = re.compile(r"^create\s+(?:unlogged\s+)?table\s+if\s+not\s+exists\b", re.I)
CREATE_TABLE = re.compile(r"^create\s+(?:unlogged\s+)?table\b", re.I)
# A temporary table ends with the migration session: it is not part of the resulting schema.
TEMP_TABLE = re.compile(r"^create\s+(?:(?:global|local)\s+)?temp(?:orary)?\s+table\b", re.I)
# Relations and row types whose columns the replay does not record.
UNSEEN_DDL = r"create\s+(?:or\s+replace\s+)?(?:foreign\s+table|materialized\s+view|type\s+[\w.\"]+\s+as\s*\()"
UNSEEN_STATEMENT = re.compile(rf"^{UNSEEN_DDL}", re.I)
# A body is searched as written, literals included: the SQL an `execute` runs is one. The splitter
# reads only the `create table` spelling inside a body, so `unlogged` is unseen there too.
UNSEEN_IN_BODY = re.compile(rf"\b(?:{UNSEEN_DDL}|create\s+unlogged\s+table\b)", re.I)
INHERITS = re.compile(r"\)\s*inherits\s*\(", re.I)
SELECT_INTO = re.compile(r"(?<!insert )(?<!merge )\binto\s+(?!temp\b|temporary\b)", re.I)
ROUTINE = re.compile(r"^create\s+(?:or\s+replace\s+)?(?:function|procedure)\b", re.I)
# One column identifier; `NAME` would take `unique(org_id,` of a table constraint as a name.
IDENT = r'"(?:[^"]|"")*"|[\w$]+'
ALTER_TABLE = re.compile(rf"^alter\s+table\s+(?:if\s+exists\s+)?(?:only\s+)?({TABLE_NAME})\s+(.*)$", re.I | re.S)
DROP_TABLE = re.compile(r"^drop\s+table\s+(?:if\s+exists\s+)?(.+?)(?:\s+(?:cascade|restrict))?$", re.I | re.S)
ADD = re.compile(rf"^add\s+(column\s+)?(?:if\s+not\s+exists\s+)?({IDENT})(.*)$", re.I | re.S)
DROP = re.compile(rf"^drop\s+(?:column\s+)?(?:if\s+exists\s+)?({IDENT})(?:\s+(?:cascade|restrict))?$", re.I | re.S)
RENAME_COLUMN = re.compile(rf"^rename\s+(?:column\s+)?({IDENT})\s+to\s+({IDENT})$", re.I | re.S)
RENAME_TABLE = re.compile(rf"^rename\s+to\s+({IDENT})$", re.I | re.S)
SET_SCHEMA = re.compile(rf"^set\s+schema\s+({IDENT})$", re.I | re.S)
NOT_A_COLUMN = frozenset({"constraint", "primary", "unique", "check", "foreign", "exclude", "expression", "identity"})


@dataclass(frozen=True)
class Column:
    file: str
    definition: str


Tables = dict[str, dict[str, Column]]


def split_top(text: str) -> list[str]:
    """`text` cut at the commas outside parentheses, quoted identifiers and string literals."""
    parts: list[str] = []
    depth, start, i, n = 0, 0, 0, len(text)
    while i < n:
        char = text[i]
        if char in "'\"":
            i = quoted_end(text, i, char, char == "'" and _escape_prefixed(text, i))
            continue
        if char == "(":
            depth += 1
        elif char == ")":
            depth -= 1
        elif char == "," and depth == 0:
            parts.append(text[start:i].strip())
            start = i + 1
        i += 1
    parts.append(text[start:].strip())
    return [part for part in parts if part]


def column_name(item: str) -> str | None:
    """The column a table-body item declares, or None for a table constraint or `like`."""
    if CONSTRAINT_START.match(item):
        return None
    match = re.match(IDENT, item)
    return ident(match.group(0)) if match else None


def create_table(tables: Tables, file: str, stmt: str, match: re.Match[str]) -> None:
    """Record the table's columns; `if not exists` on a known table changes nothing."""
    name = qualified(match.group(1))
    if name in tables and IF_NOT_EXISTS.match(stmt):
        return
    columns: dict[str, Column] = {}
    for item in split_top(match.group(2)):
        if (column := column_name(item)) is not None:
            columns[column] = Column(file, " ".join(item.split()))
    tables[name] = columns


def alter_table(tables: Tables, file: str, name: str, actions: str) -> None:
    table = qualified(name)
    for action in split_top(actions):
        if table not in tables:
            return
        if m := RENAME_TABLE.match(action):
            tables[f"{table.split('.')[0]}.{ident(m.group(1))}"] = tables.pop(table)
            table = f"{table.split('.')[0]}.{ident(m.group(1))}"
        elif m := SET_SCHEMA.match(action):
            moved = f"{ident(m.group(1))}.{table.split('.')[1]}"
            tables[moved] = tables.pop(table)
            table = moved
        elif m := RENAME_COLUMN.match(action):
            old, new = ident(m.group(1)), ident(m.group(2))
            if old in tables[table]:
                tables[table][new] = tables[table].pop(old)
        elif m := ADD.match(action):
            column = ident(m.group(2))
            if m.group(1) or column not in NOT_A_COLUMN:
                tables[table].setdefault(column, Column(file, " ".join(action.split())))
        elif m := DROP.match(action):
            if ident(m.group(1)) not in NOT_A_COLUMN:
                tables[table].pop(ident(m.group(1)), None)


def secret_additions(stmt: str) -> list[str]:
    """The secret-named columns a `create table` or `alter table` statement would bring in."""
    names: list[str | None] = []
    if m := TABLE.match(stmt):
        names = [column_name(item) for item in split_top(m.group(2))]
    elif m := ALTER_TABLE.match(stmt):
        for action in split_top(m.group(2)):
            if renamed := RENAME_COLUMN.match(action):
                names.append(ident(renamed.group(2)))
            elif added := ADD.match(action):
                names.append(ident(added.group(2)))
    return [name for name in names if name and secret_named(name)]


def unseen(stmt: str, body: str, embedded: bool) -> list[str]:
    """Why `stmt` can add a column the replay does not record; empty when it cannot."""
    reasons: list[str] = []
    code = blank(stmt)
    if UNSEEN_STATEMENT.match(stmt):
        reasons.append("columns the replay does not record")
    if CREATE_TABLE.match(stmt):
        if INHERITS.search(code):
            reasons.append("`inherits` copies the parent's columns")
        if (m := TABLE.match(stmt)) and any(re.match(r"like\b", item, re.I) for item in split_top(m.group(2))):
            reasons.append("`like` copies another table's columns")
    # In a body `select ... into` assigns a PL/pgSQL variable; only plain SQL makes a table of it.
    if not embedded and re.match(r"(?:select|with)\b", stmt, re.I) and SELECT_INTO.search(code):
        reasons.append("`select into` creates a table")
    if body and UNSEEN_IN_BODY.search(body):
        reasons.append("a body creates a relation or type the replay does not record")
    if body and ROUTINE.match(stmt):
        # Read the routine body as a `do` body: same splitter, so `execute` literals count too.
        inner, notes = execution_order(f"do $routine_body${body}$routine_body$")
        ran = [chunk for chunk in inner if chunk.embedded and not TEMP_TABLE.match(chunk.text)]
        reasons.extend(f"a routine body has {note}" for note in notes)
        if any(creates_unseen(chunk.text, chunk.body) for chunk in ran):
            reasons.append("a routine body creates a relation the replay does not record")
        added = sorted({column for chunk in ran for column in secret_additions(chunk.text)})
        if added:
            reasons.append(f"a routine body adds {', '.join(added)}")
    return [f"{reason}: {' '.join(stmt.split())[:60]}" for reason in reasons]


def creates_unseen(stmt: str, body: str) -> bool:
    """Whether a statement a routine runs makes a relation whose columns are not spelled out."""
    return bool(unseen(stmt, body, True)) or bool(CREATE_TABLE.match(stmt) and not TABLE.match(stmt))


def replay(files: dict[str, str]) -> tuple[Tables, list[tuple[str, str]]]:
    """The columns each table ends with after every migration, and the SQL the replay cannot read."""
    tables: Tables = {}
    unresolved: list[tuple[str, str]] = []
    for file in sorted(files):
        chunks, notes = execution_order(strip_comments(files[file]))
        unresolved.extend((file, note) for note in notes)
        for chunk in chunks:
            stmt = chunk.text
            unresolved.extend((file, note) for note in unseen(stmt, chunk.body, chunk.embedded))
            if TEMP_TABLE.match(stmt):
                continue
            if m := TABLE.match(stmt):
                create_table(tables, file, stmt, m)
            elif CREATE_TABLE.match(stmt):
                unresolved.append((file, f"create table the replay cannot read: {' '.join(stmt.split())[:60]}"))
            elif m := ALTER_TABLE.match(stmt):
                alter_table(tables, file, m.group(1), m.group(2))
            elif m := DROP_TABLE.match(stmt):
                for dropped in split_top(m.group(1)):
                    tables.pop(qualified(dropped), None)
    return tables, unresolved


def secret_named(column: str) -> bool:
    return any(word in column for word in SECRET_WORDS)


def parse_allow(text: str) -> tuple[dict[str, str], list[Finding]]:
    """`schema.table.column -> kind`, and a finding for every malformed, unknown or repeated entry."""
    entries: dict[str, str] = {}
    problems: list[Finding] = []
    for number, raw in enumerate(text.splitlines(), 1):
        if not raw.strip() or raw.lstrip().startswith("#"):
            continue
        where = f"secret-columns-allow.txt:{number}"
        fields = [field.strip() for field in raw.split("\t")]
        is_open = len(fields) > 1 and fields[1] == OPEN_KIND
        if len(fields) != (4 if is_open else 3):
            shape = "reason<TAB>receiver" if is_open else "reason"
            problems.append(Finding(where, raw[:60], "bad_entry", f"expected `schema.table.column<TAB>kind<TAB>{shape}`"))
            continue
        key, kind, reason = fields[:3]
        parts = key.split(".")
        if len(parts) != 3 or not all(parts) or re.search(r"[\s*?%]", key) or key != key.lower():
            problems.append(Finding(where, key, "bad_entry", "the name is exactly `schema.table.column`, lower case, no pattern"))
        elif is_open and key not in PLAINTEXT_OPEN_COLUMNS:
            problems.append(Finding(where, key, "open_not_permitted", f"`{OPEN_KIND}` is only for the columns named in PLAINTEXT_OPEN_COLUMNS; do not store a new plaintext secret"))
        elif not is_open and kind not in KINDS:
            problems.append(Finding(where, key, "unknown_kind", f"kind `{kind}` is not one of {', '.join(KINDS)}"))
        elif not reason:
            problems.append(Finding(where, key, "empty_reason", "say what the column holds"))
        elif is_open and not fields[3]:
            problems.append(Finding(where, key, "empty_receiver", "name who receives the open defect"))
        elif key in entries:
            problems.append(Finding(where, key, "duplicate_entry", "listed twice"))
        else:
            entries[key] = kind
    return entries, problems


def is_allowed(entries: dict[str, str], key: str) -> bool:
    return key in entries


def lint(files: dict[str, str], allow_text: str) -> list[Finding]:
    tables, unresolved = replay(files)
    allow, findings = parse_allow(allow_text)
    findings.extend(
        Finding(file, "-", "unresolved_sql", f"the replay cannot read `{note}`; a column it adds would go unseen")
        for file, note in unresolved
    )
    if not tables:
        findings.append(Finding("migrations", "-", "no_tables", "the replay found no table: the lint would pass on nothing"))
    present: set[str] = set()
    for table, columns in sorted(tables.items()):
        for column, declared in sorted(columns.items()):
            key = f"{table}.{column}"
            if not secret_named(column):
                continue
            present.add(key)
            if not is_allowed(allow, key):
                findings.append(Finding(declared.file, key, "secret_column", "a column named like a secret needs a kind and a reason in scripts/secret-columns-allow.txt, or must not exist"))
    findings.extend(
        Finding("secret-columns-allow.txt", key, "stale_entry", "no such column after the last migration")
        for key in sorted(allow)
        if key not in present
    )
    return findings


def open_warnings(entries: dict[str, str]) -> list[str]:
    return [
        f"check-no-secret-values: WARNING: {key} holds a plaintext secret ({OPEN_KIND}); this is an open defect, not an approval"
        for key, kind in sorted(entries.items())
        if kind == OPEN_KIND
    ]


def load_files(directory: Path) -> dict[str, str]:
    return {path.name: path.read_text(encoding="utf-8") for path in sorted(directory.glob("*.sql"))}


def list_columns(files: dict[str, str]) -> None:
    tables, _ = replay(files)
    for table, columns in sorted(tables.items()):
        for column, declared in sorted(columns.items()):
            if secret_named(column):
                print(f"{table}.{column}\t{declared.file}\t{declared.definition[:100]}")


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--migrations", type=Path, default=ROOT / "migrations")
    parser.add_argument("--allow", type=Path, default=ROOT / "scripts" / "secret-columns-allow.txt")
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--list", action="store_true", help="print every secret-named column with its declaring file")
    args = parser.parse_args(argv)
    if args.self_test:
        from secret_columns_selftest import run

        return run()
    files = load_files(args.migrations)
    if args.list:
        list_columns(files)
        return 0
    allow_text = args.allow.read_text(encoding="utf-8") if args.allow.exists() else ""
    findings = lint(files, allow_text)
    entries, _ = parse_allow(allow_text)
    for line in open_warnings(entries):
        print(line, file=sys.stderr)
    for finding in findings:
        print(finding, file=sys.stderr)
    if findings:
        print(f"check-no-secret-values: {len(findings)} finding(s) in {len(files)} migration(s)", file=sys.stderr)
        return 1
    counts = Counter(entries.values())
    summary = ", ".join(f"{kind} {counts[kind]}" for kind in (*KINDS, OPEN_KIND) if counts[kind])
    print(f"check-no-secret-values: {len(files)} migration(s), {len(entries)} listed secret-named column(s): {summary}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
