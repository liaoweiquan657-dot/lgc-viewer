# Release checklist

Use this checklist before publishing a GitHub release or attaching a Windows installer.

## Source repository

- [ ] Confirm the copyright holder name in `LICENSE`.
- [ ] Review the source tree for personal files, credentials, logs, screenshots, and build output.
- [ ] Confirm that every bundled model, font, native library, and dependency has a matching license or notice.
- [x] Confirm `pdf.ttf` as the Tesseract `tessconfigs` helper font under Apache-2.0; the bundled file matches the upstream 572-byte file. Copy its SHA-256 into the release manifest when one is created.
- [ ] Record dependency versions, model sources, commit identifiers where available, and SHA-256 hashes for release assets.

## Build and QA

- [ ] Build on a clean Windows 10/11 x64 machine with the .NET 8 SDK.
- [ ] Run the core test harness and retain the result.
- [ ] Test the portable package without the development checkout present.
- [ ] Test installation, first launch, file associations, upgrade, and uninstall rollback.
- [ ] Test 100%, 125%, and 150% DPI and multi-monitor movement. Physical printer testing is currently unavailable; disclose it as unverified in the release notes.
- [ ] Test representative common, RAW, multi-page, PDF, and difficult OCR inputs; document unsupported formats instead of overstating support.

## Distribution

- [ ] Decide whether the first binary release is unsigned or signed. If unsigned, disclose that Windows SmartScreen may show a warning for a new publisher.
- [ ] Include the project MIT license and all applicable third-party notices in the binary package.
- [ ] Publish ZIP/EXE and SHA-256 values as GitHub Release assets rather than committing build output to the source repository.
- [ ] Tag the exact source commit used to produce each binary asset.
