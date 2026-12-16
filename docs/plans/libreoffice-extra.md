# LibreOffice extra (0.8.0)

**Why:** people without Microsoft Office see "Needs Microsoft Office" for every document. LibreOffice is
free, and can also write formats Circularity doesn't offer today. It's large, so it stays an optional
extra: never bundled, hosted or installed by Circularity.

## What it does
- **Settings → Features → Extras:** a LibreOffice row. Not found: "Get LibreOffice" opens
  https://www.libreoffice.org/download/ in the browser, and "Locate…" picks a portable copy's
  soffice.exe. Found: "Connected" and an on/off switch. Noticed without restarting Circularity.
- **Wheel:** without either suite, "Needs Office or LibreOffice".
- **New buttons**, shown only when LibreOffice is connected:
  - Documents (DOCX, DOC, RTF, ODT): PDF, DOCX, TXT as with Word, plus ODT, RTF, EPUB
  - Spreadsheets (XLSX, XLS, ODS, CSV): PDF, XLSX, ODS, CSV (first sheet only)
  - Presentations (PPTX, PPT, ODP): PDF, PPTX, ODP
  - Visio, Publisher, Apple Pages/Numbers/Keynote: PDF, if real files come out well

## Rules
- Microsoft Office stays first for everything it already does; LibreOffice fills the gaps.
- Runs hidden with its own profile, so it never touches the user's copy or settings. One job at a time.
- Macros never run, linked content isn't fetched, and a stuck or cancelled job is stopped (whole process tree).
- Found means soffice.exe exists: uninstalling leaves an empty folder behind.

## Not included
- PDF → DOCX: LibreOffice's results are usually poor.
- Downloading or installing LibreOffice from inside the app.

## Approaches considered
1. **Command line (`soffice --headless --convert-to`)**: chosen. Simple, isolated, easy to stop.
2. UNO programming interface: faster for batches, but a long-lived process and far more code.
3. Installing through winget in the app: smoother, but the user asked for a link.
