# Third-party notices

The project code is MIT-licensed, but the repository and packaged application include or depend on components with their own licenses. Those terms remain applicable.

## Components

| Component | Version | License | Source |
|---|---:|---|---|
| PDFsharp | 6.2.4 | MIT | https://github.com/empira/PDFsharp |
| Docnet.Core | 2.6.0 | MIT | https://github.com/GowenGit/docnet |
| Magick.NET-Q8-x64 / Magick.NET.Core | 14.15.0 | Apache-2.0 | https://github.com/dlemstra/Magick.NET |
| TesseractOCR .NET wrapper | 5.5.2 | Apache-2.0 | https://github.com/charlesw/tesseract |
| Tesseract OCR and tessdata_fast models | 5.5 / bundled models | Apache-2.0 | https://github.com/tesseract-ocr/tesseract and https://github.com/tesseract-ocr/tessdata_fast |
| Tesseract PDF helper font (`pdf.ttf`) | bundled 572-byte file | Apache-2.0, from Tesseract `tessconfigs` | https://github.com/tesseract-ocr/tessconfigs/blob/main/pdf.ttf |
| RapidOcrNet | 3.0.0 | Apache-2.0 | https://github.com/BobLd/RapidOcrNet |
| RapidOCR / PaddleOCR-derived models | bundled PP-OCRv6 files | Apache-2.0 | https://github.com/RapidAI/RapidOCR and https://github.com/PaddlePaddle/PaddleOCR |
| Microsoft.ML.OnnxRuntime | 1.27.0 | MIT | https://github.com/microsoft/onnxruntime |
| SkiaSharp | 3.119.1 | MIT | https://github.com/mono/SkiaSharp |
| Clipper2 | 2.0.0 | Boost Software License 1.0 | https://github.com/AngusJohnson/Clipper2 |
| PDFium native binary | via Docnet.Core | BSD-style plus bundled notices | https://pdfium.googlesource.com/pdfium/ |
| .NET 8 Windows Desktop runtime | self-contained publish | MIT plus bundled third-party notices | https://github.com/dotnet/runtime |

The complete license texts shipped with OCR data are under `src/LgcViewer.App/OcrData/`. Portable packages also copy dependency-specific notices from the local NuGet cache when available.

## Known release checks

- `src/LgcViewer.App/OcrData/tessdata/pdf.ttf` is the small Tesseract PDF helper font. The `tesseract-ocr/tessdata_best` repository points this file to `tesseract-ocr/tessconfigs/pdf.ttf`, whose repository is Apache-2.0 licensed. The bundled file exactly matches the upstream 572-byte file; SHA-256: `c7845420925a23d88ed830a63957b8af85a66a8daff9fc90e843673b2ef1a59`. Do not treat it as covered by the project MIT license.
- PDFium and native ImageMagick notices must be present in every binary package that redistributes those native files.
- Model versions, source commits, hashes, and license files should be recorded when making a formal release.
- This repository does not intentionally redistribute Poppler; Poppler is used only by development QA scripts.

Before a release, compare the actual package contents with this document and preserve all upstream notices required by the included files.
