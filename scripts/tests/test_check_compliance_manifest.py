"""scripts/check-compliance-manifest.sh (11.8.1 AC2 and §9): each case builds a small, well-formed draft
bundle in a scratch folder, changes one thing and runs the real script on it.
"""
import re
import subprocess
import tempfile
import unittest
from pathlib import Path

SCRIPT = Path(__file__).resolve().parent.parent / "check-compliance-manifest.sh"

BILINGUAL = ["terms-of-service", "pilot-agreement", "dpa-template", "privacy-notice", "sub-processors"]
SINGLE = [
    "data-map.md",
    "processing-impact-dossier.md",
    "processing-impact-dossier-template.md",
    "transfer-dossier-process.md",
    "consent-redaction-stance.md",
]
REQUIRED = [f"{stem}{suffix}" for stem in BILINGUAL for suffix in (".vi.md", ".md")] + SINGLE

DPA_EN = "## 1. Roles\n## 2. Sub-processors\n## 3. Breach\n## 4. Audit\n## 5. Deletion\n## 6. Cross-border\n"
DPA_VI = "## 1. Vai trò\n## 2. Xử lý thứ cấp\n## 3. Vi phạm\n## 4. Kiểm toán\n## 5. Xóa\n## 6. Xuyên biên giới\n"
DATA_MAP = "| Store | Retention | Residency |\n|---|---|---|\n" + "".join(
    f"| {store} | 30 days | Singapore |\n"
    for store in ["PostgreSQL", "Object storage", "Backups", "Logs and traces", "LLM provider"]
)


DRAFT_EN = "Status: draft. This is not legal advice. It is not in force."
DRAFT_VI = "Status: draft. Đây không phải là tư vấn pháp lý. Văn bản chưa có hiệu lực."


def document(name):
    vietnamese = name.endswith(".vi.md")
    notice = DRAFT_VI if vietnamese else DRAFT_EN
    changelog = "Nhật ký thay đổi" if vietnamese else "Changelog"
    header = f"# {name}\n\nVersion 0.1.0. {notice}\n\n{changelog}\n\n"
    if name.startswith("dpa-template"):
        return header + (DPA_VI if vietnamese else DPA_EN)
    if name == "data-map.md":
        return header + DATA_MAP
    return header + "## 1. Scope\n\n1.1 [[COMPANY_NAME]] provides the service. [COUNSEL Q3]\n"


class CheckComplianceManifest(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(prefix="check-compliance-")
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        for name in [*REQUIRED, "counsel-pack.vi.md"]:
            self.write(name, document(name))
        self.write("counsel-pack.vi.md", document("counsel-pack.vi.md") + "\nQ3. Roles?\n")
        self.write_manifest()

    def write(self, name, text):
        (self.dir / name).write_text(text, encoding="utf-8")

    def edit(self, name, old, new):
        path = self.dir / name
        text = path.read_text(encoding="utf-8")
        self.assertIn(old, text)
        path.write_text(text.replace(old, new, 1), encoding="utf-8")

    def write_manifest(self, rows=None, omit=()):
        rows = rows or {}
        text = "artifacts:\n"
        for name in [*REQUIRED, "counsel-pack.vi.md"]:
            if name in omit:
                continue
            row = {"version": "0.1.0", "status": "draft", "counsel": "", "approved_at": "", "review_due": ""}
            row.update(rows.get(name, {}))
            text += f"  - file: {name}\n" + "".join(f"    {key}: {value}\n" for key, value in row.items())
        self.write("manifest.yaml", text)

    def approve_all(self, review_due="2027-06-01", **row_overrides):
        for name in REQUIRED:
            path = self.dir / name
            text = path.read_text(encoding="utf-8").replace(DRAFT_EN, "Status: approved.").replace(DRAFT_VI, "Status: approved.")
            path.write_text(re.sub(r"\[\[COMPANY_NAME\]\]|\[COUNSEL Q3\]", "Filled", text), encoding="utf-8")
        row = {"status": "approved", "counsel": "Firm A", "approved_at": "2026-12-01", "review_due": review_due}
        row.update(row_overrides)
        self.write_manifest({name: row for name in REQUIRED})

    def run_check(self, *args):
        result = subprocess.run(
            ["bash", str(SCRIPT), "--dir", str(self.dir), "--today", "2027-01-15", *args],
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
        )
        return result.returncode, result.stdout + result.stderr

    def assert_fails(self, message, *args, code=1):
        got, output = self.run_check(*args)
        self.assertEqual(got, code, output)
        self.assertIn(message, output)

    def test_drafts_close_the_gate_and_are_named(self):
        code, output = self.run_check()
        self.assertEqual(code, 1, output)
        for name in REQUIRED:
            self.assertIn(f"BLOCKED {name}: status draft", output)
        self.assertNotIn("BLOCKED counsel-pack", output)

    def test_well_formed_drafts_pass_the_structure_mode_and_placeholders_are_counted(self):
        code, output = self.run_check("--structure")
        self.assertEqual(code, 0, output)
        # Every required file but the two DPA files and the data map carries one placeholder, plus the counsel pack.
        self.assertIn(f"placeholders left to fill: {len(REQUIRED) - 3 + 1}", output)

    def test_an_approved_set_opens_the_gate(self):
        self.approve_all()
        code, output = self.run_check()
        self.assertEqual(code, 0, output)
        self.assertIn("gate: OPEN", output)

    def test_an_approved_row_with_a_draft_header_keeps_the_gate_closed(self):
        self.approve_all()
        self.edit("terms-of-service.md", "Status: approved.", DRAFT_EN)
        self.assert_fails("E terms-of-service.md: manifest says approved but the header still says draft")
        self.assert_fails("E terms-of-service.md: manifest says approved but the header still says draft", "--structure")

    def test_an_approved_row_with_a_draft_status_below_the_changelog_is_refused(self):
        self.approve_all()
        self.edit("privacy-notice.vi.md", "Nhật ký thay đổi\n\n", "Nhật ký thay đổi\n\n| Trạng thái | bản nháp |\n\n")
        self.assert_fails("E privacy-notice.vi.md: manifest says approved but the header still says draft")

    def test_an_approved_row_with_a_draft_notice_at_the_end_of_the_file_is_refused(self):
        self.approve_all()
        name = "terms-of-service.md"
        with (self.dir / name).open("a", encoding="utf-8") as text:
            text.write("\nThis document is a draft and is not in force.\n")
        self.assert_fails("the text still carries a draft notice")

    def test_an_approved_row_needs_a_header_that_says_approved(self):
        self.approve_all()
        self.edit("data-map.md", "Status: approved.", "Status: ready.")
        self.assert_fails("E data-map.md: manifest says approved but the header does not say approved")

    def test_a_counsel_value_that_names_nobody_is_refused(self):
        for counsel in ('""', "null", "~", "TBD", "n/a", "# to do", "[[DPO_NAME]]"):
            with self.subTest(counsel=counsel):
                self.approve_all(counsel=counsel)
                self.assert_fails("counsel is not named")

    def test_an_approval_dated_in_the_future_is_refused(self):
        self.approve_all(approved_at="2027-01-16")
        self.assert_fails("approved_at is in the future")

    def test_a_review_due_not_after_the_approval_is_refused(self):
        self.approve_all(review_due="2026-12-01")
        self.assert_fails("review_due is not after approved_at")

    def test_a_repeated_key_in_a_row_is_refused(self):
        self.edit("manifest.yaml", "status: draft\n", "status: draft\n    status: approved\n")
        self.assert_fails("is not a recognised manifest line", "--structure")

    def test_a_row_outside_the_folder_is_refused(self):
        self.edit("manifest.yaml", "artifacts:\n", "artifacts:\n  - file: ../outside.md\n")
        self.assert_fails("is not a recognised manifest line", "--structure")

    def test_a_linked_file_without_a_manifest_row_fails(self):
        (self.dir / "linked.md").symlink_to(self.dir / "data-map.md")
        self.assert_fails("E linked.md: file has no manifest row", "--structure")

    def test_a_longer_version_does_not_satisfy_the_row_version(self):
        self.edit("data-map.md", "Version 0.1.0.", "Version 10.1.0.")
        self.assert_fails("E data-map.md: header does not state version 0.1.0", "--structure")

    def test_a_draft_without_the_not_in_force_line_fails(self):
        self.edit("terms-of-service.vi.md", "chưa có hiệu lực", "đang soạn")
        self.assert_fails("E terms-of-service.vi.md: draft header lacks the 'not in force' line", "--structure")

    def test_a_counsel_review_file_still_needs_the_draft_notices(self):
        self.write_manifest({"data-map.md": {"status": "counsel_review"}})
        self.edit("data-map.md", " It is not in force.", "")
        self.assert_fails("E data-map.md: draft header lacks the 'not in force' line", "--structure")

    def test_one_draft_among_approved_documents_closes_the_gate(self):
        self.approve_all()
        self.edit("manifest.yaml", "status: approved", "status: counsel_review")
        self.assert_fails("BLOCKED terms-of-service.vi.md: status counsel_review")

    def test_a_file_without_a_manifest_row_fails(self):
        self.write("extra.md", document("extra.md"))
        self.assert_fails("E extra.md: file has no manifest row", "--structure")

    def test_removing_a_required_row_and_file_fails(self):
        (self.dir / "data-map.md").unlink()
        self.write_manifest(omit=("data-map.md",))
        self.assert_fails("E data-map.md: required document has no manifest row", "--structure")

    def test_a_listed_file_that_is_missing_fails(self):
        (self.dir / "consent-redaction-stance.md").unlink()
        self.assert_fails("E consent-redaction-stance.md: listed in manifest.yaml but the file is missing", "--structure")

    def test_a_missing_dpa_heading_fails_in_both_modes(self):
        self.edit("dpa-template.md", "## 3. Breach", "## 3. Incidents")
        self.assert_fails("E dpa-template.md: missing DPA heading: breach", "--lint-dpa")
        self.assert_fails("E dpa-template.md: missing DPA heading: breach", "--structure")

    def test_an_overdue_review_closes_the_gate_with_exit_2(self):
        self.approve_all(review_due="2027-01-14")
        self.assert_fails("STALE dpa-template.md: review was due 2027-01-14", code=2)

    def test_a_review_due_today_is_not_overdue(self):
        self.approve_all(review_due="2027-01-15")
        code, output = self.run_check()
        self.assertEqual(code, 0, output)

    def test_approval_without_counsel_is_refused(self):
        self.approve_all()
        self.edit("manifest.yaml", "counsel: Firm A", "counsel:")
        self.assert_fails("approved without counsel, approved_at and review_due")

    def test_approval_with_an_unfilled_placeholder_is_refused(self):
        self.approve_all()
        self.edit("terms-of-service.md", "Filled", "[[LEGAL_REP]]")
        self.assert_fails("E terms-of-service.md: approved with 1 unfilled placeholder(s)")

    def test_different_clause_numbers_between_languages_fail(self):
        self.edit("terms-of-service.md", "1.1 ", "1.2 ")
        self.assert_fails("E terms-of-service.md: clause numbers differ between vi and en", "--structure")

    def test_a_header_without_the_disclaimer_fails(self):
        self.edit("privacy-notice.vi.md", "không phải là tư vấn pháp lý", "là văn bản")
        self.assert_fails("E privacy-notice.vi.md: draft header lacks", "--structure")

    def test_an_unknown_placeholder_fails(self):
        self.edit("pilot-agreement.md", "[[COMPANY_NAME]]", "[[COMPANY]]")
        self.assert_fails("unknown placeholder [[COMPANY]]", "--structure")

    def test_a_counsel_marker_without_a_question_fails(self):
        self.edit("pilot-agreement.md", "[COUNSEL Q3]", "[COUNSEL Q30]")
        self.assert_fails("E pilot-agreement.md: Q30 is not in counsel-pack.vi.md", "--structure")

    def test_a_section_heading_names_the_store_class(self):
        self.edit("data-map.md", "| Backups | 30 days | Singapore |\n", "")
        self.edit(
            "data-map.md",
            "| Store | Retention | Residency |",
            "## 5. Backups\n\n| ID | Retention | Residency |\n|---|---|---|\n| B1 | 30 days | Singapore |\n\n"
            "## Others\n\n| Store | Retention | Residency |",
        )
        self.assert_passes_structure()

    def assert_passes_structure(self):
        code, output = self.run_check("--structure")
        self.assertEqual(code, 0, output)

    def test_a_data_map_without_a_store_class_fails(self):
        self.edit("data-map.md", "| Backups | 30 days | Singapore |\n", "")
        self.assert_fails('no row for store class "backups"', "--structure")

    def test_a_data_map_row_without_residency_fails(self):
        self.edit("data-map.md", "| Backups | 30 days | Singapore |", "| Backups | 30 days |  |")
        self.assert_fails("retention or residency is empty", "--structure")

    def test_a_manifest_line_the_script_cannot_read_fails(self):
        self.edit("manifest.yaml", "status: draft", "stauts: draft")
        self.assert_fails("is not a recognised manifest line", "--structure")


if __name__ == "__main__":
    unittest.main()
