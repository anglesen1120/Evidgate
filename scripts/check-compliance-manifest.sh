#!/usr/bin/env bash
# check-compliance-manifest.sh — the compliance-bundle gate (11.8.1 AC2 and §9).
#
# docs/compliance/manifest.yaml has one row per file of the bundle. The default
# mode is the gate on the pilot-upload checklist (12.2.1): every document needed
# before the first upload must be `approved`. A draft set is expected to fail it.
#
# Every mode except --lint-dpa checks the structure:
#   - every required document exists and has a manifest row; every file in the
#     folder (except README.md and manifest.yaml) has a row and every row a file;
#   - a header in the first 30 lines: title, version, status, changelog and, while
#     the row is not approved, the "not legal advice" line; the first 12 lines say
#     "not in force" (vi: chưa có hiệu lực) until the row is approved, and an
#     approved row whose header still says draft, not reviewed or not in force is
#     refused;
#   - only the fixed [[PLACEHOLDER]] spellings, counted and reported;
#   - every [COUNSEL Qn] marker names a question of counsel-pack.vi.md;
#   - the Vietnamese and English files of a document carry the same clause numbers;
#   - the DPA has a heading for each AC3 section;
#   - the data map lists every store class with retention and residency filled;
#   - an `approved` row names counsel, approved_at and review_due, and its file
#     has no placeholder or counsel marker left.
#
# Usage:
#   scripts/check-compliance-manifest.sh [--structure | --lint-dpa]
#                                        [--dir <folder>] [--today YYYY-MM-DD]
# Exit: 0 pass; 1 a problem or (gate) a required document not approved;
#       2 (gate) the only problem is a review_due in the past; 64 usage error.
set -uo pipefail
set -f # no globbing: manifest names are data, not patterns

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DIR="$ROOT/docs/compliance"
MODE=gate
TODAY="$(date +%Y-%m-%d)"
DATE_RE='^[0-9]{4}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])$'

# Needed before the first pilot upload. Kept here, not in the manifest, so that
# deleting a row or a file cannot take a document out of the gate.
REQUIRED="terms-of-service.vi.md terms-of-service.md
pilot-agreement.vi.md pilot-agreement.md
dpa-template.vi.md dpa-template.md
privacy-notice.vi.md privacy-notice.md
sub-processors.vi.md sub-processors.md
data-map.md processing-impact-dossier.md processing-impact-dossier-template.md
transfer-dossier-process.md consent-redaction-stance.md"
BILINGUAL="terms-of-service pilot-agreement dpa-template privacy-notice sub-processors"
NUMBERED="terms-of-service pilot-agreement dpa-template"
PLACEHOLDERS="COMPANY_NAME COMPANY_ADDRESS TAX_CODE LEGAL_REP DPO_NAME PRIVACY_EMAIL
SUPPORT_EMAIL SUPPORT_PHONE SECURITY_EMAIL EFFECTIVE_DATE COURT_OR_ARBITRATION LIABILITY_CAP
FREE_PLAN_LIMITS"

usage() {
  echo "usage: $0 [--structure | --lint-dpa] [--dir <folder>] [--today YYYY-MM-DD]" >&2
  exit 64
}

while [ $# -gt 0 ]; do
  case "$1" in
    --structure) MODE=structure ;;
    --lint-dpa) MODE=lint-dpa ;;
    --dir)
      [ $# -ge 2 ] || usage
      DIR="$2"
      shift
      ;;
    --today)
      [ $# -ge 2 ] || usage
      TODAY="$2"
      shift
      ;;
    *) usage ;;
  esac
  shift
done
[[ "$TODAY" =~ $DATE_RE ]] || usage

errors=0
err() { # FILE MESSAGE
  printf 'E %s: %s\n' "$1" "$2"
  errors=$((errors + 1))
}

# A list membership test over whitespace-separated words.
has_word() { # LIST WORD
  local item
  for item in $1; do
    [ "$item" = "$2" ] && return 0
  done
  return 1
}

# A DPA section is a heading, not a mention in running text (AC3).
lint_dpa() {
  local file topic pattern
  for file in dpa-template.md dpa-template.vi.md; do
    if [ ! -f "$DIR/$file" ]; then
      err "$file" "file is missing"
      continue
    fi
    while IFS='=' read -r topic pattern; do
      grep -E '^#{1,6} ' "$DIR/$file" | grep -qiE "$pattern" ||
        err "$file" "missing DPA heading: $topic"
    done <<'TOPICS'
roles=roles|vai trò
sub-processors=sub-?processor|thứ cấp
breach=breach|vi phạm|sự cố
audit=audit|kiểm toán
deletion or return=deletion|return|xóa|xoá|hoàn trả
cross-border=cross-border|xuyên biên giới
TOPICS
  done
}

if [ "$MODE" = lint-dpa ]; then
  lint_dpa
  [ "$errors" -eq 0 ] || exit 1
  echo "compliance DPA headings OK"
  exit 0
fi

MANIFEST="$DIR/manifest.yaml"
[ -f "$MANIFEST" ] || {
  echo "E manifest.yaml: not found in $DIR"
  exit 1
}

# One line per row: file|version|status|counsel|approved_at|review_due
rows="$(awk '
  function emit() {
    if (file != "") print file "|" v["version"] "|" v["status"] "|" v["counsel"] "|" v["approved_at"] "|" v["review_due"]
    file = ""; split("", v)
  }
  /^[[:space:]]*(#|$)/ { next }
  /^artifacts:[[:space:]]*$/ { next }
  /^  - file: [A-Za-z0-9][A-Za-z0-9._-]*[[:space:]]*$/ { emit(); file = $3; next }
  /^    (version|status|counsel|approved_at|review_due):/ && file != "" {
    key = $1; sub(/:$/, "", key)
    value = $0; sub(/^    [a-z_]+:[[:space:]]*/, "", value); sub(/[[:space:]]+$/, "", value)
    if (index(value, "|") || (key in v)) { print "BAD|" NR; next }
    v[key] = value; next
  }
  { print "BAD|" NR }
  END { emit() }
' "$MANIFEST")"

listed=""
blocked=""
overdue=""
notes=""
placeholder_total=0

while IFS='|' read -r file version status counsel approved_at review_due; do
  [ -n "$file" ] || continue
  if [ "$file" = BAD ]; then
    err manifest.yaml "line $version is not a recognised manifest line"
    continue
  fi
  if has_word "$listed" "$file"; then
    err "$file" "listed twice in manifest.yaml"
    continue
  fi
  listed="$listed $file"

  case "$status" in
    draft | counsel_review | approved) ;;
    *) err "$file" "status '$status' is not draft, counsel_review or approved" ;;
  esac
  [ -n "$version" ] || err "$file" "manifest row has no version"
  for date_value in "$approved_at" "$review_due"; do
    [ -z "$date_value" ] || [[ "$date_value" =~ $DATE_RE ]] ||
      err "$file" "'$date_value' is not a YYYY-MM-DD date"
  done

  path="$DIR/$file"
  if [ ! -f "$path" ]; then
    err "$file" "listed in manifest.yaml but the file is missing"
    continue
  fi

  header="$(head -n 30 "$path")"
  top="$(head -n 12 "$path")"
  above_log="$(awk '/[Cc]hange ?log|[Nn]hật ký thay đổi|[Ll]ịch sử thay đổi/ { exit } { print }' <<<"$header")"
  grep -q '^# ' <<<"$header" || err "$file" "header has no '# ' title"
  if [ -n "$version" ]; then
    version_re="${version//./\\.}"
    grep -qE "(^|[^0-9.])${version_re}(\$|[^0-9.]|\\.(\$|[^0-9]))" <<<"$above_log" ||
      err "$file" "header does not state version $version above the changelog"
  fi
  grep -qiE 'status|trạng thái' <<<"$header" || err "$file" "header has no status"
  grep -qiE 'change ?log|nhật ký thay đổi|lịch sử thay đổi' <<<"$header" ||
    err "$file" "header has no changelog"
  if [ "$status" != approved ]; then
    case "$file" in
      *.vi.md) disclaimer='(không|chưa) phải (là )?(ý kiến )?tư vấn pháp (lý|luật)'; in_force='chưa có hiệu lực' ;;
      *) disclaimer='not legal advice'; in_force='not in force' ;;
    esac
    grep -qiE "$disclaimer" <<<"$header" ||
      err "$file" "draft header lacks the 'not legal advice' line"
    grep -qiE "$in_force" <<<"$top" ||
      err "$file" "draft header lacks the 'not in force' line in its first 12 lines"
  else
    # The manifest says approved: the file itself must say so too.
    if grep -qiE 'draft|bản nháp|counsel_review|not (been )?reviewed by counsel|chưa được luật sư rà soát|not in force|chưa có hiệu lực' <<<"$above_log" ||
      grep -qiE '(status|trạng thái)[^[:alnum:]]*(draft|counsel_review|bản nháp)' <<<"$header"; then
      err "$file" "manifest says approved but the header still says draft, not reviewed or not in force"
    fi
    if grep -qiE 'this document is a draft|is not in force|has not been reviewed by counsel|văn bản này là bản nháp|chưa có hiệu lực|chưa được luật sư rà soát' "$path"; then
      err "$file" "manifest says approved but the text still carries a draft notice"
    fi
    grep -qiE '(status|trạng thái)[^[:alnum:]]*(approved|đã duyệt)' <<<"$top" ||
      err "$file" "manifest says approved but the header does not say approved"
  fi

  count=0
  while IFS= read -r token; do
    [ -n "$token" ] || continue
    count=$((count + 1))
    name="${token#\[\[}"
    has_word "$PLACEHOLDERS" "${name%\]\]}" || err "$file" "unknown placeholder $token"
  done <<<"$(grep -oE '\[\[[^]]*\]\]' "$path")"
  if [ "$count" -gt 0 ]; then
    placeholder_total=$((placeholder_total + count))
    notes="$notes
  $file: $count"
  fi

  markers="$(grep -oE '\[COUNSEL[^]]*\]' "$path" | grep -vxF '[COUNSEL Qn]' | sort -u)"
  while IFS= read -r marker; do
    [ -n "$marker" ] || continue
    if ! [[ "$marker" =~ ^\[COUNSEL\ Q[0-9]+(,\ Q[0-9]+)*\]$ ]]; then
      err "$file" "malformed counsel marker $marker"
      continue
    fi
    while IFS= read -r question; do
      grep -qw -- "$question" "$DIR/counsel-pack.vi.md" 2>/dev/null ||
        err "$file" "$question is not in counsel-pack.vi.md"
    done <<<"$(grep -oE 'Q[0-9]+' <<<"$marker")"
  done <<<"$markers"

  if [ "$status" = approved ]; then
    [ -n "$counsel" ] && [ -n "$approved_at" ] && [ -n "$review_due" ] ||
      err "$file" "approved without counsel, approved_at and review_due"
    case "$(printf '%s' "$counsel" | tr '[:upper:]' '[:lower:]' | tr -d "\"' ")" in
      '' | null | '~' | tbd | none | n/a | '#'* | '[['*)
        [ -z "$counsel" ] || err "$file" "counsel is not named" ;;
    esac
    if [[ "$approved_at" =~ $DATE_RE ]] && [[ "$review_due" =~ $DATE_RE ]]; then
      [[ "$approved_at" > "$TODAY" ]] && err "$file" "approved_at is in the future"
      [[ "$review_due" > "$approved_at" ]] || err "$file" "review_due is not after approved_at"
    fi
    [ "$count" -eq 0 ] || err "$file" "approved with $count unfilled placeholder(s)"
    [ -z "$markers" ] || err "$file" "approved with open counsel markers"
  elif has_word "$REQUIRED" "$file"; then
    blocked="$blocked
BLOCKED $file: status ${status:-empty}, not approved"
  fi
  if [[ "$review_due" =~ $DATE_RE ]] && [[ "$review_due" < "$TODAY" ]]; then
    overdue="$overdue
STALE $file: review was due $review_due"
  fi
done <<<"$rows"

for file in $REQUIRED; do
  has_word "$listed" "$file" || err "$file" "required document has no manifest row"
done

while IFS= read -r path; do
  [ -n "$path" ] || continue
  file="${path#"$DIR"/}"
  case "$file" in
    README.md | manifest.yaml) continue ;;
  esac
  has_word "$listed" "$file" || err "$file" "file has no manifest row"
done <<<"$(find "$DIR" \( -type f -o -type l \) ! -name '.*' | sort)"

# Clause numbers: '## 3. Title' headings and lines starting with '3.2 '.
clause_numbers() { # FILE
  awk '
    /^##+[[:space:]]+[0-9]+(\.[0-9]+)*[.)]?[[:space:]]/ { n = $2 }
    /^[0-9]+(\.[0-9]+)+\.?[[:space:]]/ { n = $1 }
    n != "" { sub(/[.)]$/, "", n); print n; n = "" }
  ' "$1" | sort
}

for stem in $BILINGUAL; do
  vi="$DIR/$stem.vi.md"
  en="$DIR/$stem.md"
  [ -f "$vi" ] && [ -f "$en" ] || continue
  vi_numbers="$(clause_numbers "$vi")"
  en_numbers="$(clause_numbers "$en")"
  if [ "$vi_numbers" != "$en_numbers" ]; then
    differing="$(comm -3 <(printf '%s\n' "$vi_numbers") <(printf '%s\n' "$en_numbers") |
      tr -d '\t' | tr '\n' ' ')"
    err "$stem.md" "clause numbers differ between vi and en: $differing"
  elif [ -z "$vi_numbers" ] && has_word "$NUMBERED" "$stem"; then
    err "$stem.md" "no numbered clause found"
  fi
done

lint_dpa

# The data map is the retention register: each store class of AC4 needs a table
# row whose Retention and Residency cells are filled. The class is named by the
# row's first cell or by its "## " section heading (parentheses ignored).
if [ -f "$DIR/data-map.md" ]; then
  while IFS= read -r problem; do
    [ -z "$problem" ] || err data-map.md "$problem"
  done <<<"$(awk -F'|' '
    function trim(s) { gsub(/^[[:space:]]+|[[:space:]]+$/, "", s); return s }
    function empty(s) { return s == "" || s == "-" || s == "—" || tolower(s) == "tbd" }
    /^## / { section = $0; gsub(/\([^)]*\)/, "", section) }
    !/^\|/ { header = 0; retention = 0; residency = 0; next }
    !header {
      header = 1
      for (i = 2; i < NF; i++) {
        name = tolower($i)
        if (name ~ /retention/) retention = i
        if (name ~ /residency/) residency = i
      }
      next
    }
    !retention || !residency || /^[|:[:space:]-]+$/ { next }
    {
      store = tolower(section " " trim($2))
      if (empty(trim($retention)) || empty(trim($residency))) {
        print "line " NR ": retention or residency is empty"
        next
      }
      if (store ~ /postgres|database/) seen["database"] = 1
      if (store ~ /object storage|bucket/) seen["object storage"] = 1
      if (store ~ /backup/) seen["backups"] = 1
      if (store ~ /log|trace/) seen["logs/traces"] = 1
      if (store ~ /provider/) seen["providers"] = 1
    }
    END {
      n = split("database,object storage,backups,logs/traces,providers", classes, ",")
      for (i = 1; i <= n; i++)
        if (!(classes[i] in seen))
          print "no row for store class \"" classes[i] "\" in a table with Retention and Residency columns"
    }
  ' "$DIR/data-map.md")"
fi

printf 'placeholders left to fill: %d%s\n' "$placeholder_total" "$notes"

if [ "$MODE" = structure ]; then
  [ -z "$overdue" ] || printf '%s\n' "${overdue#?}"
  if [ "$errors" -gt 0 ]; then
    echo "compliance structure: $errors problem(s)"
    exit 1
  fi
  echo "compliance structure OK (approval status not checked)"
  exit 0
fi

[ -z "$blocked" ] || printf '%s\n' "${blocked#?}"
[ -z "$overdue" ] || printf '%s\n' "${overdue#?}"
if [ "$errors" -gt 0 ] || [ -n "$blocked" ]; then
  echo "compliance gate: CLOSED; do not accept pilot uploads"
  exit 1
fi
if [ -n "$overdue" ]; then
  echo "compliance gate: CLOSED; review overdue"
  exit 2
fi
echo "compliance gate: OPEN; every required document is approved"
