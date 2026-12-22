# ADR-0014 — PDF engine for test case report downloads

Legend: ✅ verified with link · ⚠️ unverified · `[INFERENCE]` — mark every external claim with one of these.

## Status

accepted

## Date

2026-11-27

## Context

13.10.3-T4 needs a PDF download of a stored test case report snapshot (open item OI-13-603). The renderer must lay out headings, wrapped paragraphs and tables over many pages with Vietnamese text, run with no network or file access, and carry a licence the ADR-0005 allow-list accepts. PdfPig (already a dependency, ADR-0002) only reads PDF text; it has no layout engine.

## Decision

Use PDFsharp-MigraDoc 6.2.4 (MIT) to render the format-neutral `ReportDocument`. Two embedded static Public Sans TTFs (Regular, Bold; SIL OFL 1.1, text shipped beside them as `PublicSans-OFL.txt`) are the only fonts; a custom font resolver serves them from assembly resources, so the renderer reads no system font and no file. PdfPig remains extraction-only and is used by tests to read the produced PDF. `System.Security.Cryptography.Pkcs` is pinned centrally at 10.0.13 because PDFsharp's own dependency range (8.0.1) is lower than the runtime's patched line.

An oversized report is refused, never truncated, and the stored snapshot stays complete. All input-sized PDF limits are checked before layout starts: 6,500 rows (headings, paragraphs, table rows and table header rows), 2,000,000 characters and 30,000 physical wrapped lines (the longest cell per table row, plus paragraph, heading, title and notice lines). The 2,000-page cap stays as a post-layout backstop. A PDF refusal is a typed 422 `report_pdf_limit_exceeded` whose `error.details[0]` carries `path: /format`, `reason` naming the limit (`pdf_rows`, `pdf_characters`, `pdf_lines` or `pdf_pages`), `limit` and `actual`, with a message pointing to XLSX or DOCX; XLSX and DOCX keep 413 `payload_too_large`. One PDF render runs per API process (`static SemaphoreSlim(1,1)`, `Wait(0)`, no queue); a second PDF download while one renders is 429 `rate_limited` with `Retry-After`, and the lease is released on success, refusal, failure and cancellation.

Every PDF text is composed to NFC and checked against the embedded faces' cmap through PDFsharp's public `GlyphHelper.GlyphIndexFromCodePoint` on both Regular and Bold (no hand-kept coverage table). A code point neither face can draw is printed visibly as `[U+XXXX]`, an astral code point as one marker with five or six hex digits; when any marker was used the document carries one explanatory line in the report's language (`vi` or `en`). Composed and decomposed Vietnamese input therefore renders without markers. MigraDoc neither splits a table row across pages nor breaks inside a word, so the renderer wraps long text itself: ordinary lines use a 0.6 em average glyph width, and an inside-a-word break uses a conservative 1.0 em per glyph so an unbroken run of W or M stays on the page; tall cells continue in further rows.

## Alternatives rejected

- QuestPDF: its community licence is not an OSI licence and is revenue-gated, so it fails ADR-0005.
- iText: AGPL-3.0, fails ADR-0005.
- PdfPig document builder: no table or wrapping layout; we would write a layout engine, which the code rules forbid without an ADR.
- Print stylesheet of the web report: needs the T6 web report and a headless browser, and gives no server-side download.

## Consequences

Two new packages in the Worker/API image: about 2.1 MB of PDFsharp and MigraDoc assemblies plus 124 KiB of fonts (127,041 bytes). The size is added to the pending owner decision on Worker image size (carried row "Worker ICU image and PdfPig"). PDF output is not byte-stable (random trailer ids); tests compare extracted text. Known open risk recorded, not fixed: MigraDoc layout is not cancellable and a PDF render runs inside the tenant read transaction. Unblocks 13.10.3-T4 and the download route.

## Evidence

- ✅ MIT licence, net10.0 assemblies, version 6.2.4: https://api.nuget.org/v3-flatcontainer/pdfsharp-migradoc/6.2.4/pdfsharp-migradoc.nuspec
- ✅ ADR-0002 package rows added for PDFsharp-MigraDoc and Pkcs, with licence links.
- ✅ Advisory check: the GitHub advisory database query for NuGet package PDFsharp returned no advisories on 2026-11-27 (https://api.github.com/advisories?ecosystem=nuget&affects=PDFsharp).
- ✅ Assembly sizes measured from the restored package: 2,122,752 bytes across the PdfSharp and MigraDoc dlls the project references; embedded fonts 127,041 bytes including the OFL text (61,236 Regular + 61,416 Bold + 4,389 OFL).
- ✅ Peak memory measured 2026-12-22 with throwaway harnesses outside the worktree (`/tmp/s714-perf`, deleted after) under `DOTNET_GCHeapHardLimit=0x18000000` (384 MiB, `GC.GetGCMemoryInfo().TotalAvailableMemoryBytes` 402,653,184), Release build, Workstation GC (`DOTNET_gcServer=0`, as the Api compose environment sets): earlier vi report: 6,500 rows (header + 6,499 six-column single-line rows) peak RSS 272,760,832 bytes (260.1 MiB), 2.5–4.3 s; 40,000 wrapped lines (one paragraph of 39,999 newlines) peak RSS 165,576,704 bytes (157.9 MiB), ~117 s (dominated by non-cancellable MigraDoc layout). Combined caps on final code (assembly SHA-256 `7717E734B8DDE41D881184EAEE4219FA2EE2DC0C3FC95C20C8EB21EBE95C1E06`), en report, six-column table (the widest table the mapper emits), every value an uncovered CJK ideograph so each becomes an 8-character `[U+4E2D]` marker filling one 8-glyph line: 6,500 rows (header + 6,499 data), 30,000 lines (title 1 + header 6 + data 29,992 + notice 1), 1,439,912 prepared characters (< 2,000,000), 39,000 cell paragraphs and 179,988 cell lines; bare run peak RSS 408,649,728 bytes (389.7 MiB, includes native PDFsharp/MigraDoc memory), GC heap size 318,798,168 bytes (304.0 MiB) and committed 331,857,920 bytes (316.5 MiB) of the 384 MiB limit, PDF 1,335,279 bytes, 9.5 s; with a 64 MiB live baseline simulating the API heap it also completed: peak RSS 470,663,168 bytes (448.9 MiB), GC committed 391,233,536 bytes (373.1 MiB), 4.6 s. A 40,000-line combined shape on Workstation GC passed but left little GC headroom and failed with a 128 MiB simulated baseline, so `DefaultMaxLines` was lowered from 40,000 to 30,000; Server GC under the same limit OOM'd at 30,000 and 40,000, but the Api compose environment pins `DOTNET_gcServer=0`.
- ✅ Glyph coverage comes from the embedded cmap via `PdfSharp.Fonts.GlyphHelper.GlyphIndexFromCodePoint`; both faces cover the same 565 BMP code points (0 differ, 0 astral), and U+2192, U+2713, U+0416, U+4E2D and U+1F600 return glyph 0 on both faces.
- ⚠️ Whether the Worker image must trim `PdfSharp.WPFonts.dll` (421 KB, unused) is not measured.

## Revisit trigger

A published advisory against PDFsharp or MigraDoc, a licence change, a report needing more than the PDF caps, or the owner decision on image size removing the dependency.
