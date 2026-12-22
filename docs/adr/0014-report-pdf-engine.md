# ADR-0014 — PDF engine for test case report downloads

Legend: ✅ verified with link · ⚠️ unverified · `[INFERENCE]` — mark every external claim with one of these.

## Status

accepted

## Date

2026-11-27

## Context

13.10.3-T4 needs a PDF download of a stored test case report snapshot (open item OI-13-603). The renderer must lay out headings, wrapped paragraphs and tables over many pages with Vietnamese text, run with no network or file access, and carry a licence the ADR-0005 allow-list accepts. PdfPig (already a dependency, ADR-0002) only reads PDF text; it has no layout engine.

## Decision

Use PDFsharp-MigraDoc 6.2.4 (MIT) to render the format-neutral `ReportDocument`. Two embedded static Public Sans TTFs (Regular, Bold; SIL OFL 1.1, text shipped beside them as `PublicSans-OFL.txt`) are the only fonts; a custom font resolver serves them from assembly resources, so the renderer reads no system font and no file. PdfPig remains extraction-only and is used by tests to read the produced PDF. `System.Security.Cryptography.Pkcs` is pinned centrally at 10.0.13 because PDFsharp's own dependency range (8.0.1) is lower than the runtime's patched line. An oversized report is refused with `render_too_large`, never truncated: before layout at 20,000 headings, paragraphs and table rows or 2,000,000 characters, and after layout at 2,000 pages. MigraDoc neither splits a table row across pages nor breaks inside a word, so the renderer wraps long text itself and continues a tall cell in further rows.

## Alternatives rejected

- QuestPDF: its community licence is not an OSI licence and is revenue-gated, so it fails ADR-0005.
- iText: AGPL-3.0, fails ADR-0005.
- PdfPig document builder: no table or wrapping layout; we would write a layout engine, which the code rules forbid without an ADR.
- Print stylesheet of the web report: needs the T6 web report and a headless browser, and gives no server-side download.

## Consequences

Two new packages in the Worker/API image: about 2.1 MB of PDFsharp and MigraDoc assemblies plus 123 KiB of fonts. The size is added to the pending owner decision on Worker image size (carried row "Worker ICU image and PdfPig"). PDF output is not byte-stable (random trailer ids); tests compare extracted text. Unblocks 13.10.3-T4 and the download route.

## Evidence

- ✅ MIT licence, net10.0 assemblies, version 6.2.4: https://api.nuget.org/v3-flatcontainer/pdfsharp-migradoc/6.2.4/pdfsharp-migradoc.nuspec
- ✅ ADR-0002 package rows added for PDFsharp-MigraDoc and Pkcs, with licence links.
- ✅ Advisory check: the GitHub advisory database query for NuGet package PDFsharp returned no advisories on 2026-11-27 (https://api.github.com/advisories?ecosystem=nuget&affects=PDFsharp).
- ✅ Assembly sizes measured from the restored package: 2,122,752 bytes across the PdfSharp and MigraDoc dlls the project references; fonts 127,649 bytes including the OFL text.
- ⚠️ Whether the Worker image must trim `PdfSharp.WPFonts.dll` (421 KB, unused) is not measured.

## Revisit trigger

A published advisory against PDFsharp or MigraDoc, a licence change, a report needing more than the PDF caps, or the owner decision on image size removing the dependency.
