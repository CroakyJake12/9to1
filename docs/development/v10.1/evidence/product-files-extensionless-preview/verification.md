# D-0078: Extensionless and unknown-extension text preview/Open in Files

Date: 2026-12-25. Product branch `product/v10.1-production`.

## Fixture finding

The QA profile72 file previously reported as `QA Note.txt` truncated to `QA`
is physically present on disk as an extensionless file named `QA` (27 bytes),
not as a spaced filename: `drive.json` records `name: "QA"`, `contentType: null`.
A separate control `QANote.txt` was indexed with `text/plain`. The spaced name
case (`QA Note.txt`) is handled correctly on disk and in the Files UI.

## Implementation

- `FilesNativeBrowserService.IsTextPreviewCandidate` now accepts extensionless
  files and unknown/other non-binary extensions instead of only a short text
  extension allow-list, while excluding common binary/package extensions
  (`exe`, `msi`, `apk`, image, archive, media, office, database and similar).
  The existing bounded UTF-8 read remains the authority: the selected revision
  must match its SHA-256, bytes are capped at 1 MiB/65,536 characters, and
  binary/control data is truthfully refused rather than shown as mojibake.
- Refusal and unavailable-open messages now explain the limitation and next
  step; extensionless Files rows are labelled `File · no extension` instead of
  only `File`.
- Open and Preview both route extensionless/unknown plain-text files to the
  read-only text preview; no writes, code execution or link execution occur.

## Verified through the real product UI

- Guarded Release build of `Haven.Desktop.csproj`: exit 0.
- Real desktop X11 (`:98`, 1440x920), fresh disposable profile with
  `Documents/9to1/Canvas` containing extensionless `QA`, spaced `QA Note.txt`,
  `QANote.txt` and binary `QABinary.unknown`:
  1. Files listed all four files; spaced `QA Note.txt` kept its full name and
     TXT badge (`spaced-name-preview.png`).
  2. Selecting extensionless `QA` showed `File · no extension` and an enabled
     `Preview text` action (`extensionless-details.png`); activating it rendered
     the file's actual UTF-8 text read-only (`extensionless-preview-text.png`).
  3. Toolbar `Open` on the same extensionless file also opened the read-only
     preview (`extensionless-open-preview.png`).
  4. Selecting binary `QABinary.unknown` and choosing Preview produced the
     honest refusal "This file contains binary/control data and cannot be shown
     as plain text." with no crash or writes
     (`unknown-extension-binary-refusal.png`).
