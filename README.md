# FileFlow

> **Everything your files need. One place.**

FileFlow is an all-in-one, local-first desktop file conversion, compression, organization, duplicate-detection, and PDF management suite built with **C#**, **.NET 10**, and **Avalonia UI**. Derived from the open-source [Filee](https://github.com/KnifeLemon/Filee) project, FileFlow preserves Filee's multi-engine conversion core, radial donut launcher, presets, watch folders, and CLI while introducing a redesigned workspace experience.

---

## Feature Overview

- **Home Dashboard**: Real-time statistics computed directly from local conversion records (total conversions, files processed, storage saved via compression, and failed conversions), quick actions, drag-and-drop staging, and recent activity with retry/open/undo support.
- **Advanced Conversion Queue**: Multi-file conversion staging with automatic format compatibility detection (`ConverterCatalog`), per-file and overall progress tracking, pause/resume controls, individual file or job cancellation, failed job retry, error reporting, and live ETA calculation.
- **Smart File Compression**: Dedicated batch compression workspace for images, PDFs, video, and audio (where FFmpeg is available) with quality presets, real-time size estimates, async image preview, original file preservation (`PreserveOriginalFiles` and only-keep-smaller protection), and actual post-compression byte savings.
- **Duplicate File Finder**: Safe, three-stage duplicate detection pipeline (`file size` -> `64 KB head/tail partial hash` -> `full SHA-256`) across one or more selected folders, grouped copies with wasted-space calculation, one-click *select copies except oldest*, explicit confirmation, Recycle Bin / Trash removal only (never automatic deletion), and graceful handling of inaccessible directories.
- **PDF Tools Workspace**: Load one or more PDFs to inspect document metadata (`Title`, `Author`, `Subject`, `Creator`, PDF version, page count, size), preview rendered thumbnails and active pages, **merge** PDFs with source bookmarks, **split** by page count / parts / custom range, **extract** selected pages, **rotate** individual or all pages, **reorder** or **remove** pages, and stamp footer **page numbers**.
- **Conversion History**: Locally persisted conversion, compression, and PDF logs (`history.json`) with search, file-type & status filters, newest/oldest sorting, repeat-conversion support, output folder reveal, error inspection, and confirmation before clearing.
- **File Organization Tools**: Storage breakdown by file category, folder scanning, filtering by extension, minimum size, and modified date, plus explicit user-confirmed move, rename, and Trash actions.
- **Settings & Themes**: Full Dark (`#111318` / `#7C6CFF`) and Light (`#F5F6FA` / `#6957E8`) themes plus System mode and accent presets, default save location, preserve-originals default, completion/error notification toggles, startup behavior, presets manager, radial donut customizer, watch folders, and engine manager.
- **Preserved Filee Power Features**: Radial drag-and-drop donut toolbar, browser drops, File Explorer context menus, watch folders, batch rename rules, and the `filee` CLI.

---

## Screenshots

| Home Dashboard | Conversion Queue |
| --- | --- |
| *Home Dashboard (Dark & Light themes with real conversion metrics and quick actions)* | *Multi-file queue with live progress, pause/resume, per-file status, and ETA* |

| Smart Compression & Organize | PDF Tools Workspace |
| --- | --- |
| *Quality presets, duplicate hash groups, and storage usage breakdown* | *Page thumbnails, live preview, merge, split, rotate, reorder, and metadata* |

---

## Technology Stack

- **Runtime & Language**: .NET 10 (`net10.0`), C#
- **UI Framework**: Avalonia UI (`12.1.4`), CommunityToolkit.Mvvm
- **Imaging & Graphics**: Magick.NET (`Magick.NET-Q8-AnyCPU`), SkiaSharp, Svg.Skia
- **PDF Processing**: PDFsharp (`MIT`), PDFtoImage (PDFium), PdfPig
- **Optional External Engines** (downloaded cleanly inside Settings → Engines): FFmpeg (video/audio), Ghostscript (PDF compression/PS), LibreOffice, Pandoc, calibre, rhwp, Tesseract OCR
- **Testing**: xUnit v3 (`xunit.v3`), Avalonia Headless testing

---

## Installation & Build Instructions

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (Windows 10/11 x64, Linux x64/ARM64, or macOS)
- Git

### Clone & Build

```bash
git clone https://github.com/Cyrus-Hackman/FileFlow.git
cd FileFlow
dotnet restore Filee.slnx
dotnet build Filee.slnx
```

### Run the Desktop Application

```bash
dotnet run --project src/Filee.App/Filee.App.csproj
```

### Run Tests

```bash
dotnet test Filee.slnx
```

### Command Line (`filee-cli`)

FileFlow includes the existing CLI powered by the same conversion engines and presets:

```bash
dotnet run --project src/Filee.Cli/Filee.Cli.csproj -- convert photo.heic --to jpg
dotnet run --project src/Filee.Cli/Filee.Cli.csproj -- convert *.png --to webp --quality 80 -o converted
```

---

## Supported Functionality & Formats

FileFlow retains Filee's format catalog across documents, images, audio, video, archives, e-books, subtitles, fonts, CAD, 3D models, structured data, and geospatial vectors:

- **Images**: PNG, JPG/JPEG, WEBP, HEIC/HEIF, AVIF, TIFF, BMP, GIF, ICO, TGA, SVG, PSD, RAW camera formats (DNG, CR2, CR3, NEF, ARW, RAF, RW2, ORF)
- **Documents & Office**: PDF, DOCX, DOC, ODT, RTF, TXT, Markdown, HTML, HWP/HWPX, XLSX/XLS/ODS/CSV/TSV, PPTX/PPT/ODP
- **Audio & Video** *(requires FFmpeg)*: MP4, MKV, MOV, WEBM, AVI, GIF, APNG, MP3, M4A, AAC, WAV, FLAC, OGG, OPUS, ALAC
- **Archives**: ZIP, 7Z, TAR, TAR.GZ, TAR.ZST, RAR (read), ISO
- **PDF Tools**: Merge, split (by page count, parts, or range), extract pages, rotate, reorder, remove pages, footer page numbers, and metadata inspection

*(Formats marked with external engine dependencies prompt clean local installation through Settings → Engines and degrade gracefully when absent.)*

---

## Privacy

FileFlow processes files locally on your computer and never uploads your documents or telemetry. Duplicate file removals always go through explicit user selection and confirmation before moving to the operating system Recycle Bin / Trash.

---

## Roadmap

- Saved compression profiles and batch naming templates directly inside the Compress workspace
- Drag-to-reorder thumbnail interactions inside the PDF workspace grid
- Multi-folder empty-directory cleanup and rule-based auto-organization previews
- Automated cross-platform release packaging under FileFlow branding

---

## Credits & Attribution

FileFlow is derived from the open-source **[Filee](https://github.com/KnifeLemon/Filee)** project created by **Myeonggu Kim ([KnifeLemon](https://github.com/KnifeLemon))** and Filee contributors.

- Original repository: https://github.com/KnifeLemon/Filee
- Derivative repository: https://github.com/Cyrus-Hackman/FileFlow

---

## License

Licensed under the **MIT License** — see [`LICENSE`](LICENSE).
`Copyright (c) 2026 Myeonggu Kim (KnifeLemon) and Filee contributors`

Third-party libraries and conversion engines retain their respective licenses listed in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
