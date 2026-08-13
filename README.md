# LGC Viewer

LGC Viewer is a Windows desktop image and document viewer with local OCR and PDF utilities. It is designed for offline use and keeps OCR processing on the local machine.

This repository is a pre-release source distribution. The current target is Windows 10/11 x64 and .NET 8. The application is still being validated across less-common image formats, DPI configurations, printers, and clean machines.

## Features

- Common image viewing, zooming, rotation, cropping, and basic image tools
- PDF preview, page management, annotations, and export helpers
- Local OCR using RapidOCR/PP-OCR models with Tesseract fallback paths
- Portable self-contained Windows x64 packaging
- Optional user-level Windows integration scripts

## Build from source

Install the .NET 8 SDK and ensure `dotnet` is available on PATH. From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build_viewer.ps1
```

To use an SDK at a custom path:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\build_viewer.ps1 -DotnetPath 'C:\path\to\dotnet.exe'
```

The build script restores packages, builds the solution, and runs the core test harness. The application can be started with:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\run_viewer.ps1
```

For a self-contained Windows x64 package:

```powershell
powershell -ExecutionPolicy Bypass -File .\scripts\publish_portable.ps1
```

## Scope and limitations

The repository does not claim that every file extension supported by the underlying libraries has been fully validated. Real-world coverage, large files, unusual camera formats, multi-monitor DPI, and installer round-trip testing remain release-gate items. Physical printer testing is not available in the current environment and is therefore explicitly unverified.

The source tree contains local OCR models and supporting data. Review `THIRD_PARTY_NOTICES.md` before redistributing source or binaries. Do not treat the project MIT license as a replacement for a third-party license.

## Privacy

OCR and document processing are intended to run locally. This project does not intentionally upload opened files to a remote service. Please review the code and dependencies before using it with sensitive data.

## License

Project code is released under the MIT License. MIT permits commercial use; users and redistributors must still comply with the licenses and notices for bundled third-party software, models, fonts, and native libraries.

See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for the dependency inventory and known release checks.

## Contributions and security

Please read [CONTRIBUTING.md](CONTRIBUTING.md) before submitting changes. For security-sensitive reports, follow [SECURITY.md](SECURITY.md) and avoid posting exploit details publicly until a fix or mitigation is available.
