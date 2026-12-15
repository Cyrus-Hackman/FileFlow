# FileFlow

<div align="center">

**Everything your files need. One place.**

A local-first desktop suite for converting, compressing, organizing, deduplicating, and managing PDF files.

[![CI](https://github.com/Cyrus-Hackman/FileFlow/actions/workflows/ci.yml/badge.svg)](https://github.com/Cyrus-Hackman/FileFlow/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Cyrus-Hackman/FileFlow?label=release)](https://github.com/Cyrus-Hackman/FileFlow/releases/latest)
[![License](https://img.shields.io/badge/license-MIT-green.svg)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)

[Features](#features) · [Quick Start](#quick-start) · [Formats](#supported-formats) · [Privacy](#privacy) · [License](#license)

</div>

---

## Why FileFlow?

FileFlow combines a fast conversion workflow with practical everyday file tools in one desktop workspace:

- **Local-first** — files stay on your computer.
- **One workspace** — conversion, compression, PDF tools, organization, and history together.
- **Multi-engine** — built-in readers plus optional engines for specialized formats.
- **Cross-platform** — Windows, Linux, and macOS support.
- **Open source** — built with C#, .NET 10, and Avalonia UI.

---

## Features

| Workspace | What it does |
| --- | --- |
| **Home Dashboard** | Live conversion statistics, quick actions, drag-and-drop staging, and recent activity with retry/open/undo controls. |
| **Conversion Queue** | Multi-file staging, format detection, live progress, pause/resume, per-file status, cancellation, retry, and ETA. |
| **Compression** | Batch image, PDF, video, and audio compression with quality presets, previews, original-file protection, and byte savings. |
| **Duplicate Finder** | Safe size → partial hash → SHA-256 matching, wasted-space totals, copy selection, confirmation, and Trash/Recycle Bin removal. |
| **PDF Tools** | Merge, split, extract, rotate, reorder, remove pages, add page numbers, inspect metadata, and preview pages. |
| **History** | Searchable local logs for conversions, compression, and PDF operations with repeat and output-folder actions. |
| **Organization** | Storage breakdown, extension/size/date filters, and confirmed move, rename, and Trash operations. |
| **Settings** | Dark, light, and system themes, accent presets, startup behavior, presets, radial toolbar, watch folders, and engines. |

FileFlow also keeps the radial drag-and-drop toolbar, browser drops, Explorer/Finder integration, watch folders, batch rename rules, and `filee` CLI.

---

## Preview

| Home Dashboard | Conversion Queue |
| --- | --- |
| Real conversion metrics, quick actions, and recent activity | Multi-file queue with progress, status, pause/resume, and ETA |

| Compression & Organization | PDF Workspace |
| --- | --- |
| Quality presets, duplicate groups, and storage breakdown | Page previews, metadata, merge, split, rotate, and reorder |

> Screenshots are stored in the project documentation and can be added to this README as the visual set evolves.

---

## Supported Formats

FileFlow supports a broad format catalog across documents, images, audio, video, archives, e-books, subtitles, fonts, CAD, 3D, structured data, and geospatial vectors.

| Category | Formats |
| --- | --- |
| **Images** | PNG, JPG/JPEG, WEBP, HEIC/HEIF, AVIF, TIFF, BMP, GIF, ICO, TGA, SVG, PSD, RAW camera formats |
| **Documents** | PDF, DOCX, DOC, ODT, RTF, TXT, Markdown, HTML, HWP/HWPX, XLSX/XLS/ODS/CSV/TSV, PPTX/PPT/ODP |
| **Audio & Video** | MP4, MKV, MOV, WEBM, AVI, GIF, APNG, MP3, M4A, AAC, WAV, FLAC, OGG, OPUS, ALAC |
| **Archives** | ZIP, 7Z, TAR, TAR.GZ, TAR.ZST, RAR (read), ISO |
| **PDF Tools** | Merge, split, extract, rotate, reorder, remove pages, page numbers, and metadata inspection |

Some formats require optional engines. FileFlow can download supported engines from **Settings → Engines** and gracefully handles engines that are unavailable.

---

## Quick Start

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Git

### Clone and build

```powershell
git clone https://github.com/Cyrus-Hackman/FileFlow.git
cd FileFlow
dotnet restore Filee.slnx
dotnet build Filee.slnx
```

### Run the desktop app

```powershell
dotnet run --project .\src\Filee.App\Filee.App.csproj
```

### Run tests

```powershell
dotnet test Filee.slnx
```

### Run the CLI

```powershell
dotnet run --project .\src\Filee.Cli\Filee.Cli.csproj -- convert photo.heic --to jpg
dotnet run --project .\src\Filee.Cli\Filee.Cli.csproj -- convert *.png --to webp --quality 80 -o converted
```

---

## Technology

| Area | Technology |
| --- | --- |
| Runtime | .NET 10, C# |
| UI | Avalonia UI, CommunityToolkit.Mvvm |
| Imaging | Magick.NET, SkiaSharp, Svg.Skia |
| PDF | PDFsharp, PDFtoImage/PDFium, PdfPig |
| Engines | FFmpeg, Ghostscript, LibreOffice, Pandoc, calibre, rhwp, Tesseract OCR |
| Tests | xUnit v3, Avalonia Headless |

---

## Privacy

FileFlow processes files locally. It does not upload documents or telemetry.

Duplicate removal is always explicit: FileFlow only moves selected copies to the operating system Recycle Bin or Trash after confirmation.

---

## Roadmap

- Saved compression profiles and batch naming templates
- Drag-to-reorder PDF thumbnail interactions
- Multi-folder empty-directory cleanup
- Rule-based organization previews
- Automated cross-platform release packaging

---

## Credits

FileFlow builds on the open-source Filee conversion core and keeps the MIT-licensed code available for reuse and modification.

The original MIT copyright notice is preserved in [`LICENSE`](LICENSE).

---

## License

Licensed under the **MIT License**. See [`LICENSE`](LICENSE) for the full terms.

Third-party libraries and conversion engines retain their respective licenses in [`THIRD-PARTY-NOTICES.md`](THIRD-PARTY-NOTICES.md).
