using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace LgcViewer.Core;

public static class OcrOfficeExporter
{
    private const string WordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string SpreadsheetNamespace = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string OfficeRelationshipsNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ContentTypesNamespace = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const int WordContentWidthDxa = 9638;

    public static void ExportWord(OcrStructuredDocument document, string outputPath)
    {
        ValidateDocument(document, outputPath);
        WriteAtomicPackage(outputPath, archive =>
        {
            WriteXmlEntry(archive, "[Content_Types].xml", WriteWordContentTypes);
            WriteXmlEntry(archive, "_rels/.rels", writer => WriteRootRelationships(writer, "word/document.xml"));
            WriteXmlEntry(archive, "docProps/core.xml", writer => WriteCoreProperties(writer, "LGC Viewer OCR Word Export"));
            WriteXmlEntry(archive, "docProps/app.xml", writer => WriteAppProperties(writer, "LGC Viewer"));
            WriteXmlEntry(archive, "word/document.xml", writer => WriteWordDocument(writer, document));
            WriteXmlEntry(archive, "word/styles.xml", WriteWordStyles);
            WriteXmlEntry(archive, "word/_rels/document.xml.rels", WriteWordDocumentRelationships);
        });
    }

    public static void ExportExcel(OcrStructuredDocument document, string outputPath)
    {
        ValidateDocument(document, outputPath);
        var sheets = BuildWorkbookSheets(document);
        WriteAtomicPackage(outputPath, archive =>
        {
            WriteXmlEntry(archive, "[Content_Types].xml", writer => WriteWorkbookContentTypes(writer, sheets.Count));
            WriteXmlEntry(archive, "_rels/.rels", writer => WriteRootRelationships(writer, "xl/workbook.xml"));
            WriteXmlEntry(archive, "docProps/core.xml", writer => WriteCoreProperties(writer, "LGC Viewer OCR Excel Export"));
            WriteXmlEntry(archive, "docProps/app.xml", writer => WriteAppProperties(writer, "LGC Viewer"));
            WriteXmlEntry(archive, "xl/workbook.xml", writer => WriteWorkbook(writer, sheets));
            WriteXmlEntry(archive, "xl/_rels/workbook.xml.rels", writer => WriteWorkbookRelationships(writer, sheets.Count));
            WriteXmlEntry(archive, "xl/styles.xml", WriteWorkbookStyles);
            for (var index = 0; index < sheets.Count; index++)
            {
                var sheet = sheets[index];
                WriteXmlEntry(archive, $"xl/worksheets/sheet{index + 1}.xml", writer => WriteWorksheet(writer, sheet));
            }
        });
    }

    private static void ValidateDocument(OcrStructuredDocument document, string outputPath)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        if (document.Pages.Count == 0)
        {
            throw new ArgumentException("没有可导出的 OCR 页面。", nameof(document));
        }

        foreach (var page in document.Pages)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(page.SourceName);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page.PageNumber);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page.PixelWidth);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page.PixelHeight);
        }
    }

    private static void WriteAtomicPackage(string outputPath, Action<ZipArchive> writer)
    {
        var fullPath = Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = File.Create(temporaryPath))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
            {
                writer(archive);
            }

            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void WriteXmlEntry(ZipArchive archive, string path, Action<XmlWriter> write)
    {
        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        using var xml = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
            CloseOutput = false
        });
        write(xml);
    }

    private static void WriteWordContentTypes(XmlWriter writer)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("Types", ContentTypesNamespace);
        WriteContentDefault(writer, "rels", "application/vnd.openxmlformats-package.relationships+xml");
        WriteContentDefault(writer, "xml", "application/xml");
        WriteContentOverride(writer, "/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml");
        WriteContentOverride(writer, "/word/styles.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml");
        WriteContentOverride(writer, "/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml");
        WriteContentOverride(writer, "/docProps/app.xml", "application/vnd.openxmlformats-officedocument.extended-properties+xml");
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWorkbookContentTypes(XmlWriter writer, int sheetCount)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("Types", ContentTypesNamespace);
        WriteContentDefault(writer, "rels", "application/vnd.openxmlformats-package.relationships+xml");
        WriteContentDefault(writer, "xml", "application/xml");
        WriteContentOverride(writer, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
        WriteContentOverride(writer, "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
        for (var index = 1; index <= sheetCount; index++)
        {
            WriteContentOverride(writer, $"/xl/worksheets/sheet{index}.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
        }

        WriteContentOverride(writer, "/docProps/core.xml", "application/vnd.openxmlformats-package.core-properties+xml");
        WriteContentOverride(writer, "/docProps/app.xml", "application/vnd.openxmlformats-officedocument.extended-properties+xml");
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteContentDefault(XmlWriter writer, string extension, string contentType)
    {
        writer.WriteStartElement("Default", ContentTypesNamespace);
        writer.WriteAttributeString("Extension", extension);
        writer.WriteAttributeString("ContentType", contentType);
        writer.WriteEndElement();
    }

    private static void WriteContentOverride(XmlWriter writer, string partName, string contentType)
    {
        writer.WriteStartElement("Override", ContentTypesNamespace);
        writer.WriteAttributeString("PartName", partName);
        writer.WriteAttributeString("ContentType", contentType);
        writer.WriteEndElement();
    }

    private static void WriteRootRelationships(XmlWriter writer, string officeDocumentTarget)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("Relationships", PackageRelationshipsNamespace);
        WriteRelationship(writer, "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", officeDocumentTarget);
        WriteRelationship(writer, "rId2", "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties", "docProps/core.xml");
        WriteRelationship(writer, "rId3", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties", "docProps/app.xml");
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteRelationship(XmlWriter writer, string id, string type, string target)
    {
        writer.WriteStartElement("Relationship", PackageRelationshipsNamespace);
        writer.WriteAttributeString("Id", id);
        writer.WriteAttributeString("Type", type);
        writer.WriteAttributeString("Target", target);
        writer.WriteEndElement();
    }

    private static void WriteCoreProperties(XmlWriter writer, string title)
    {
        const string coreNamespace = "http://schemas.openxmlformats.org/package/2006/metadata/core-properties";
        const string dcNamespace = "http://purl.org/dc/elements/1.1/";
        const string termsNamespace = "http://purl.org/dc/terms/";
        const string xsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
        writer.WriteStartDocument();
        writer.WriteStartElement("cp", "coreProperties", coreNamespace);
        writer.WriteAttributeString("xmlns", "dc", null, dcNamespace);
        writer.WriteAttributeString("xmlns", "dcterms", null, termsNamespace);
        writer.WriteAttributeString("xmlns", "xsi", null, xsiNamespace);
        writer.WriteElementString("dc", "title", dcNamespace, title);
        writer.WriteElementString("dc", "creator", dcNamespace, "LGC Viewer");
        writer.WriteElementString("cp", "lastModifiedBy", coreNamespace, "LGC Viewer");
        writer.WriteStartElement("dcterms", "created", termsNamespace);
        writer.WriteAttributeString("xsi", "type", xsiNamespace, "dcterms:W3CDTF");
        writer.WriteString("2000-01-01T00:00:00Z");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteAppProperties(XmlWriter writer, string application)
    {
        const string appNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/extended-properties";
        writer.WriteStartDocument();
        writer.WriteStartElement("Properties", appNamespace);
        writer.WriteElementString("Application", appNamespace, application);
        writer.WriteElementString("AppVersion", appNamespace, "1.0");
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWordDocumentRelationships(XmlWriter writer)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("Relationships", PackageRelationshipsNamespace);
        WriteRelationship(writer, "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml");
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWordDocument(XmlWriter writer, OcrStructuredDocument document)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("w", "document", WordNamespace);
        writer.WriteStartElement("w", "body", WordNamespace);
        for (var pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            var page = document.Pages[pageIndex];
            WriteWordParagraph(writer, $"{page.SourceName} · 第 {page.PageNumber} 页", "Heading1");
            WriteWordParagraph(
                writer,
                $"{page.PixelWidth}×{page.PixelHeight} 像素 · 平均置信度 {page.MeanConfidence * 100:0.0}% · 检出 {page.Tables.Count} 个表格",
                "Normal",
                color: "667085",
                sizeHalfPoints: 20);
            WriteWordParagraph(writer, "识别文本", "Heading2");
            var lines = NormalizeText(page.Text).Split('\n');
            foreach (var line in lines)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    WriteWordParagraph(writer, line.Trim(), "Normal");
                }
            }

            foreach (var table in page.Tables)
            {
                WriteWordParagraph(writer, $"识别表格 {table.TableNumber}（{table.Rows.Count} 行 × {table.ColumnCount} 列）", "Heading2");
                WriteWordTable(writer, table);
            }

            if (pageIndex + 1 < document.Pages.Count)
            {
                WriteWordPageBreak(writer);
            }
        }

        writer.WriteStartElement("w", "sectPr", WordNamespace);
        writer.WriteStartElement("w", "pgSz", WordNamespace);
        writer.WriteAttributeString("w", "w", WordNamespace, "11906");
        writer.WriteAttributeString("w", "h", WordNamespace, "16838");
        writer.WriteEndElement();
        writer.WriteStartElement("w", "pgMar", WordNamespace);
        writer.WriteAttributeString("w", "top", WordNamespace, "1134");
        writer.WriteAttributeString("w", "right", WordNamespace, "1134");
        writer.WriteAttributeString("w", "bottom", WordNamespace, "1134");
        writer.WriteAttributeString("w", "left", WordNamespace, "1134");
        writer.WriteAttributeString("w", "header", WordNamespace, "708");
        writer.WriteAttributeString("w", "footer", WordNamespace, "708");
        writer.WriteAttributeString("w", "gutter", WordNamespace, "0");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWordParagraph(
        XmlWriter writer,
        string text,
        string style,
        string? color = null,
        int? sizeHalfPoints = null,
        bool bold = false)
    {
        writer.WriteStartElement("w", "p", WordNamespace);
        writer.WriteStartElement("w", "pPr", WordNamespace);
        writer.WriteStartElement("w", "pStyle", WordNamespace);
        writer.WriteAttributeString("w", "val", WordNamespace, style);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("w", "r", WordNamespace);
        if (color is not null || sizeHalfPoints is not null || bold)
        {
            writer.WriteStartElement("w", "rPr", WordNamespace);
            if (bold)
            {
                writer.WriteElementString("w", "b", WordNamespace, string.Empty);
            }

            if (color is not null)
            {
                writer.WriteStartElement("w", "color", WordNamespace);
                writer.WriteAttributeString("w", "val", WordNamespace, color);
                writer.WriteEndElement();
            }

            if (sizeHalfPoints is not null)
            {
                writer.WriteStartElement("w", "sz", WordNamespace);
                writer.WriteAttributeString("w", "val", WordNamespace, sizeHalfPoints.Value.ToString(CultureInfo.InvariantCulture));
                writer.WriteEndElement();
                writer.WriteStartElement("w", "szCs", WordNamespace);
                writer.WriteAttributeString("w", "val", WordNamespace, sizeHalfPoints.Value.ToString(CultureInfo.InvariantCulture));
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteStartElement("w", "t", WordNamespace);
        if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
        {
            writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
        }

        writer.WriteString(text);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteWordPageBreak(XmlWriter writer)
    {
        writer.WriteStartElement("w", "p", WordNamespace);
        writer.WriteStartElement("w", "r", WordNamespace);
        writer.WriteStartElement("w", "br", WordNamespace);
        writer.WriteAttributeString("w", "type", WordNamespace, "page");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteWordTable(XmlWriter writer, OcrDetectedTable table)
    {
        var columnCount = Math.Max(1, table.ColumnCount);
        var baseWidth = WordContentWidthDxa / columnCount;
        var widths = Enumerable.Repeat(baseWidth, columnCount).ToArray();
        widths[^1] += WordContentWidthDxa - widths.Sum();
        writer.WriteStartElement("w", "tbl", WordNamespace);
        writer.WriteStartElement("w", "tblPr", WordNamespace);
        writer.WriteStartElement("w", "tblW", WordNamespace);
        writer.WriteAttributeString("w", "w", WordNamespace, WordContentWidthDxa.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("w", "type", WordNamespace, "dxa");
        writer.WriteEndElement();
        writer.WriteStartElement("w", "tblInd", WordNamespace);
        writer.WriteAttributeString("w", "w", WordNamespace, "120");
        writer.WriteAttributeString("w", "type", WordNamespace, "dxa");
        writer.WriteEndElement();
        writer.WriteStartElement("w", "tblLayout", WordNamespace);
        writer.WriteAttributeString("w", "type", WordNamespace, "fixed");
        writer.WriteEndElement();
        WriteWordTableBorders(writer);
        writer.WriteStartElement("w", "tblCellMar", WordNamespace);
        foreach (var (name, value) in new[] { ("top", "80"), ("left", "120"), ("bottom", "80"), ("right", "120") })
        {
            writer.WriteStartElement("w", name, WordNamespace);
            writer.WriteAttributeString("w", "w", WordNamespace, value);
            writer.WriteAttributeString("w", "type", WordNamespace, "dxa");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("w", "tblGrid", WordNamespace);
        foreach (var width in widths)
        {
            writer.WriteStartElement("w", "gridCol", WordNamespace);
            writer.WriteAttributeString("w", "w", WordNamespace, width.ToString(CultureInfo.InvariantCulture));
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
        {
            var row = table.Rows[rowIndex];
            writer.WriteStartElement("w", "tr", WordNamespace);
            writer.WriteStartElement("w", "trPr", WordNamespace);
            writer.WriteElementString("w", "cantSplit", WordNamespace, string.Empty);
            if (rowIndex == 0)
            {
                writer.WriteElementString("w", "tblHeader", WordNamespace, string.Empty);
            }

            writer.WriteEndElement();
            for (var column = 0; column < columnCount; column++)
            {
                var text = column < row.Cells.Count ? row.Cells[column] : string.Empty;
                writer.WriteStartElement("w", "tc", WordNamespace);
                writer.WriteStartElement("w", "tcPr", WordNamespace);
                writer.WriteStartElement("w", "tcW", WordNamespace);
                writer.WriteAttributeString("w", "w", WordNamespace, widths[column].ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("w", "type", WordNamespace, "dxa");
                writer.WriteEndElement();
                writer.WriteStartElement("w", "vAlign", WordNamespace);
                writer.WriteAttributeString("w", "val", WordNamespace, "center");
                writer.WriteEndElement();
                if (rowIndex == 0)
                {
                    writer.WriteStartElement("w", "shd", WordNamespace);
                    writer.WriteAttributeString("w", "val", WordNamespace, "clear");
                    writer.WriteAttributeString("w", "fill", WordNamespace, "E8EEF5");
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
                writer.WriteStartElement("w", "p", WordNamespace);
                writer.WriteStartElement("w", "pPr", WordNamespace);
                writer.WriteStartElement("w", "spacing", WordNamespace);
                writer.WriteAttributeString("w", "after", WordNamespace, "0");
                writer.WriteAttributeString("w", "line", WordNamespace, "280");
                writer.WriteAttributeString("w", "lineRule", WordNamespace, "auto");
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteStartElement("w", "r", WordNamespace);
                if (rowIndex == 0)
                {
                    writer.WriteStartElement("w", "rPr", WordNamespace);
                    writer.WriteElementString("w", "b", WordNamespace, string.Empty);
                    writer.WriteEndElement();
                }

                writer.WriteElementString("w", "t", WordNamespace, text);
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private static void WriteWordTableBorders(XmlWriter writer)
    {
        writer.WriteStartElement("w", "tblBorders", WordNamespace);
        foreach (var name in new[] { "top", "left", "bottom", "right", "insideH", "insideV" })
        {
            writer.WriteStartElement("w", name, WordNamespace);
            writer.WriteAttributeString("w", "val", WordNamespace, "single");
            writer.WriteAttributeString("w", "sz", WordNamespace, "4");
            writer.WriteAttributeString("w", "space", WordNamespace, "0");
            writer.WriteAttributeString("w", "color", WordNamespace, "C9D3DF");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private static void WriteWordStyles(XmlWriter writer)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("w", "styles", WordNamespace);
        writer.WriteStartElement("w", "docDefaults", WordNamespace);
        writer.WriteStartElement("w", "rPrDefault", WordNamespace);
        writer.WriteStartElement("w", "rPr", WordNamespace);
        WriteWordFonts(writer);
        WriteWordSize(writer, 22);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("w", "pPrDefault", WordNamespace);
        writer.WriteStartElement("w", "pPr", WordNamespace);
        WriteWordSpacing(writer, 0, 120, 300);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        WriteWordParagraphStyle(writer, "Normal", "Normal", 22, null, 0, 120, 300, bold: false, isDefault: true);
        WriteWordParagraphStyle(writer, "Heading1", "heading 1", 32, "2E74B5", 360, 200, 300, bold: true, keepNext: true);
        WriteWordParagraphStyle(writer, "Heading2", "heading 2", 26, "2E74B5", 280, 140, 300, bold: true, keepNext: true);
        WriteWordParagraphStyle(writer, "Heading3", "heading 3", 24, "1F4D78", 200, 100, 300, bold: true, keepNext: true);
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWordParagraphStyle(
        XmlWriter writer,
        string styleId,
        string name,
        int size,
        string? color,
        int before,
        int after,
        int line,
        bool bold,
        bool isDefault = false,
        bool keepNext = false)
    {
        writer.WriteStartElement("w", "style", WordNamespace);
        writer.WriteAttributeString("w", "type", WordNamespace, "paragraph");
        writer.WriteAttributeString("w", "styleId", WordNamespace, styleId);
        if (isDefault)
        {
            writer.WriteAttributeString("w", "default", WordNamespace, "1");
        }

        writer.WriteStartElement("w", "name", WordNamespace);
        writer.WriteAttributeString("w", "val", WordNamespace, name);
        writer.WriteEndElement();
        writer.WriteElementString("w", "qFormat", WordNamespace, string.Empty);
        writer.WriteStartElement("w", "pPr", WordNamespace);
        if (keepNext)
        {
            writer.WriteElementString("w", "keepNext", WordNamespace, string.Empty);
        }

        WriteWordSpacing(writer, before, after, line);
        writer.WriteEndElement();
        writer.WriteStartElement("w", "rPr", WordNamespace);
        WriteWordFonts(writer);
        if (bold)
        {
            writer.WriteElementString("w", "b", WordNamespace, string.Empty);
        }

        if (color is not null)
        {
            writer.WriteStartElement("w", "color", WordNamespace);
            writer.WriteAttributeString("w", "val", WordNamespace, color);
            writer.WriteEndElement();
        }

        WriteWordSize(writer, size);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteWordFonts(XmlWriter writer)
    {
        writer.WriteStartElement("w", "rFonts", WordNamespace);
        writer.WriteAttributeString("w", "ascii", WordNamespace, "Calibri");
        writer.WriteAttributeString("w", "hAnsi", WordNamespace, "Calibri");
        writer.WriteAttributeString("w", "eastAsia", WordNamespace, "Microsoft YaHei");
        writer.WriteAttributeString("w", "cs", WordNamespace, "Calibri");
        writer.WriteEndElement();
    }

    private static void WriteWordSize(XmlWriter writer, int halfPoints)
    {
        writer.WriteStartElement("w", "sz", WordNamespace);
        writer.WriteAttributeString("w", "val", WordNamespace, halfPoints.ToString(CultureInfo.InvariantCulture));
        writer.WriteEndElement();
        writer.WriteStartElement("w", "szCs", WordNamespace);
        writer.WriteAttributeString("w", "val", WordNamespace, halfPoints.ToString(CultureInfo.InvariantCulture));
        writer.WriteEndElement();
    }

    private static void WriteWordSpacing(XmlWriter writer, int before, int after, int line)
    {
        writer.WriteStartElement("w", "spacing", WordNamespace);
        writer.WriteAttributeString("w", "before", WordNamespace, before.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("w", "after", WordNamespace, after.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("w", "line", WordNamespace, line.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("w", "lineRule", WordNamespace, "auto");
        writer.WriteEndElement();
    }

    private static IReadOnlyList<WorkbookSheet> BuildWorkbookSheets(OcrStructuredDocument document)
    {
        var sheets = new List<WorkbookSheet>();
        var summaryRows = new List<IReadOnlyList<WorkbookCell>>
        {
            new WorkbookCell[]
            {
                TextCell("来源文件", 1), TextCell("页码", 1), TextCell("图像尺寸", 1), TextCell("字符数", 1),
                TextCell("平均置信度", 1), TextCell("表格数", 1)
            }
        };
        foreach (var page in document.Pages)
        {
            summaryRows.Add(new WorkbookCell[]
            {
                TextCell(page.SourceName, 2), NumberCell(page.PageNumber, 3), TextCell($"{page.PixelWidth}×{page.PixelHeight}", 2),
                NumberCell(page.Text.Count(character => !char.IsWhiteSpace(character)), 3), NumberCell(page.MeanConfidence, 4),
                NumberCell(page.Tables.Count, 3)
            });
        }

        sheets.Add(new WorkbookSheet("识别摘要", summaryRows, [30, 10, 16, 12, 16, 12], FreezeHeader: true, AutoFilter: true));
        var textRows = new List<IReadOnlyList<WorkbookCell>>
        {
            new WorkbookCell[] { TextCell("来源文件", 1), TextCell("页码", 1), TextCell("识别文本", 1) }
        };
        foreach (var page in document.Pages)
        {
            textRows.Add(new WorkbookCell[] { TextCell(page.SourceName, 2), NumberCell(page.PageNumber, 3), TextCell(NormalizeText(page.Text), 5) });
        }

        sheets.Add(new WorkbookSheet("识别全文", textRows, [30, 10, 100], FreezeHeader: true, AutoFilter: true));
        var usedNames = new HashSet<string>(sheets.Select(sheet => sheet.Name), StringComparer.OrdinalIgnoreCase);
        for (var pageIndex = 0; pageIndex < document.Pages.Count; pageIndex++)
        {
            var page = document.Pages[pageIndex];
            foreach (var table in page.Tables)
            {
                var tableRows = new List<IReadOnlyList<WorkbookCell>>();
                for (var rowIndex = 0; rowIndex < table.Rows.Count; rowIndex++)
                {
                    tableRows.Add(table.Rows[rowIndex].Cells.Select(cell => TableCell(cell, rowIndex == 0)).ToArray());
                }

                var widths = Enumerable.Range(0, Math.Max(1, table.ColumnCount))
                    .Select(column => CalculateColumnWidth(table.Rows.Select(row => column < row.Cells.Count ? row.Cells[column] : string.Empty)))
                    .ToArray();
                var proposedName = $"P{pageIndex + 1:000}_表{table.TableNumber:00}";
                var name = UniqueSheetName(proposedName, usedNames);
                sheets.Add(new WorkbookSheet(name, tableRows, widths, FreezeHeader: true, AutoFilter: true));
            }
        }

        return sheets;
    }

    private static WorkbookCell TextCell(string value, int style) => new(value ?? string.Empty, null, style);
    private static WorkbookCell NumberCell(double value, int style) => new(null, value, style);

    private static WorkbookCell TableCell(string value, bool header)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (header)
        {
            return TextCell(trimmed, 1);
        }

        var hasProtectedLeadingZero = trimmed.Length > 1 && trimmed[0] == '0' && trimmed[1] != '.';
        if (!hasProtectedLeadingZero && double.TryParse(
                trimmed,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands,
                CultureInfo.InvariantCulture,
                out var number))
        {
            return NumberCell(number, trimmed.Contains(".", StringComparison.Ordinal) ? 6 : 3);
        }

        return TextCell(trimmed, 2);
    }

    private static double CalculateColumnWidth(IEnumerable<string> values)
    {
        var maximum = values.Select(VisualCharacterWidth).DefaultIfEmpty(8).Max();
        return Math.Clamp(maximum + 3, 10, 36);
    }

    private static int VisualCharacterWidth(string value) =>
        value.Sum(character => character > 255 ? 2 : 1);

    private static string UniqueSheetName(string proposed, ISet<string> used)
    {
        var invalid = new HashSet<char>([':', '\\', '/', '?', '*', '[', ']']);
        var clean = new string(proposed.Where(character => !invalid.Contains(character)).ToArray());
        if (clean.Length == 0)
        {
            clean = "表格";
        }

        clean = clean.Length > 31 ? clean[..31] : clean;
        var candidate = clean;
        var suffix = 2;
        while (!used.Add(candidate))
        {
            var marker = $"_{suffix++}";
            candidate = clean[..Math.Min(clean.Length, 31 - marker.Length)] + marker;
        }

        return candidate;
    }

    private static void WriteWorkbook(XmlWriter writer, IReadOnlyList<WorkbookSheet> sheets)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("workbook", SpreadsheetNamespace);
        writer.WriteAttributeString("xmlns", "r", null, OfficeRelationshipsNamespace);
        writer.WriteStartElement("bookViews", SpreadsheetNamespace);
        writer.WriteStartElement("workbookView", SpreadsheetNamespace);
        writer.WriteAttributeString("activeTab", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("sheets", SpreadsheetNamespace);
        for (var index = 0; index < sheets.Count; index++)
        {
            writer.WriteStartElement("sheet", SpreadsheetNamespace);
            writer.WriteAttributeString("name", sheets[index].Name);
            writer.WriteAttributeString("sheetId", (index + 1).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("r", "id", OfficeRelationshipsNamespace, $"rId{index + 1}");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteStartElement("calcPr", SpreadsheetNamespace);
        writer.WriteAttributeString("calcId", "191029");
        writer.WriteAttributeString("fullCalcOnLoad", "1");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWorkbookRelationships(XmlWriter writer, int sheetCount)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("Relationships", PackageRelationshipsNamespace);
        for (var index = 1; index <= sheetCount; index++)
        {
            WriteRelationship(writer, $"rId{index}", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet", $"worksheets/sheet{index}.xml");
        }

        WriteRelationship(writer, $"rId{sheetCount + 1}", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml");
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWorkbookStyles(XmlWriter writer)
    {
        writer.WriteStartDocument();
        writer.WriteStartElement("styleSheet", SpreadsheetNamespace);
        writer.WriteStartElement("fonts", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "2");
        WriteSpreadsheetFont(writer, bold: false, color: null);
        WriteSpreadsheetFont(writer, bold: true, color: "FFFFFF");
        writer.WriteEndElement();
        writer.WriteStartElement("fills", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "3");
        WriteSpreadsheetFill(writer, null, "none");
        WriteSpreadsheetFill(writer, null, "gray125");
        WriteSpreadsheetFill(writer, "5B6FD8", "solid");
        writer.WriteEndElement();
        writer.WriteStartElement("borders", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "2");
        WriteSpreadsheetBorder(writer, includeLines: false);
        WriteSpreadsheetBorder(writer, includeLines: true);
        writer.WriteEndElement();
        writer.WriteStartElement("cellStyleXfs", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("xf", SpreadsheetNamespace);
        writer.WriteAttributeString("numFmtId", "0");
        writer.WriteAttributeString("fontId", "0");
        writer.WriteAttributeString("fillId", "0");
        writer.WriteAttributeString("borderId", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("cellXfs", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "7");
        WriteSpreadsheetXf(writer, 0, 0, 0, horizontal: null, wrap: false);
        WriteSpreadsheetXf(writer, 1, 2, 1, horizontal: "center", wrap: true, numberFormatId: 49);
        WriteSpreadsheetXf(writer, 0, 0, 1, horizontal: "left", wrap: true, numberFormatId: 49);
        WriteSpreadsheetXf(writer, 0, 0, 1, horizontal: "right", wrap: false, numberFormatId: 1);
        WriteSpreadsheetXf(writer, 0, 0, 1, horizontal: "right", wrap: false, numberFormatId: 10);
        WriteSpreadsheetXf(writer, 0, 0, 0, horizontal: "left", wrap: true, numberFormatId: 49);
        WriteSpreadsheetXf(writer, 0, 0, 1, horizontal: "right", wrap: false, numberFormatId: 2);
        writer.WriteEndElement();
        writer.WriteStartElement("cellStyles", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "1");
        writer.WriteStartElement("cellStyle", SpreadsheetNamespace);
        writer.WriteAttributeString("name", "Normal");
        writer.WriteAttributeString("xfId", "0");
        writer.WriteAttributeString("builtinId", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("dxfs", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "0");
        writer.WriteEndElement();
        writer.WriteStartElement("tableStyles", SpreadsheetNamespace);
        writer.WriteAttributeString("count", "0");
        writer.WriteAttributeString("defaultTableStyle", "TableStyleMedium2");
        writer.WriteAttributeString("defaultPivotStyle", "PivotStyleLight16");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteSpreadsheetFont(XmlWriter writer, bool bold, string? color)
    {
        writer.WriteStartElement("font", SpreadsheetNamespace);
        if (bold)
        {
            writer.WriteElementString("b", SpreadsheetNamespace, string.Empty);
        }

        writer.WriteStartElement("sz", SpreadsheetNamespace);
        writer.WriteAttributeString("val", "11");
        writer.WriteEndElement();
        if (color is not null)
        {
            writer.WriteStartElement("color", SpreadsheetNamespace);
            writer.WriteAttributeString("rgb", "FF" + color);
            writer.WriteEndElement();
        }

        writer.WriteStartElement("name", SpreadsheetNamespace);
        writer.WriteAttributeString("val", "Microsoft YaHei UI");
        writer.WriteEndElement();
        writer.WriteStartElement("family", SpreadsheetNamespace);
        writer.WriteAttributeString("val", "2");
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteSpreadsheetFill(XmlWriter writer, string? color, string patternType)
    {
        writer.WriteStartElement("fill", SpreadsheetNamespace);
        writer.WriteStartElement("patternFill", SpreadsheetNamespace);
        writer.WriteAttributeString("patternType", patternType);
        if (color is not null)
        {
            writer.WriteStartElement("fgColor", SpreadsheetNamespace);
            writer.WriteAttributeString("rgb", "FF" + color);
            writer.WriteEndElement();
            writer.WriteStartElement("bgColor", SpreadsheetNamespace);
            writer.WriteAttributeString("indexed", "64");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteSpreadsheetBorder(XmlWriter writer, bool includeLines)
    {
        writer.WriteStartElement("border", SpreadsheetNamespace);
        foreach (var name in new[] { "left", "right", "top", "bottom" })
        {
            writer.WriteStartElement(name, SpreadsheetNamespace);
            if (includeLines)
            {
                writer.WriteAttributeString("style", "thin");
                writer.WriteStartElement("color", SpreadsheetNamespace);
                writer.WriteAttributeString("rgb", "FFD8DEE8");
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        }

        writer.WriteElementString("diagonal", SpreadsheetNamespace, string.Empty);
        writer.WriteEndElement();
    }

    private static void WriteSpreadsheetXf(
        XmlWriter writer,
        int fontId,
        int fillId,
        int borderId,
        string? horizontal,
        bool wrap,
        int numberFormatId = 0)
    {
        writer.WriteStartElement("xf", SpreadsheetNamespace);
        writer.WriteAttributeString("numFmtId", numberFormatId.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("fontId", fontId.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("fillId", fillId.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("borderId", borderId.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("xfId", "0");
        if (numberFormatId != 0) writer.WriteAttributeString("applyNumberFormat", "1");
        if (fontId != 0) writer.WriteAttributeString("applyFont", "1");
        if (fillId != 0) writer.WriteAttributeString("applyFill", "1");
        if (borderId != 0) writer.WriteAttributeString("applyBorder", "1");
        if (horizontal is not null || wrap)
        {
            writer.WriteAttributeString("applyAlignment", "1");
            writer.WriteStartElement("alignment", SpreadsheetNamespace);
            if (horizontal is not null) writer.WriteAttributeString("horizontal", horizontal);
            writer.WriteAttributeString("vertical", "center");
            if (wrap) writer.WriteAttributeString("wrapText", "1");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private static void WriteWorksheet(XmlWriter writer, WorkbookSheet sheet)
    {
        var rowCount = sheet.Rows.Count;
        var columnCount = Math.Max(1, sheet.Rows.Select(row => row.Count).DefaultIfEmpty(1).Max());
        var lastCell = ColumnName(columnCount) + Math.Max(1, rowCount).ToString(CultureInfo.InvariantCulture);
        writer.WriteStartDocument();
        writer.WriteStartElement("worksheet", SpreadsheetNamespace);
        writer.WriteStartElement("dimension", SpreadsheetNamespace);
        writer.WriteAttributeString("ref", $"A1:{lastCell}");
        writer.WriteEndElement();
        writer.WriteStartElement("sheetViews", SpreadsheetNamespace);
        writer.WriteStartElement("sheetView", SpreadsheetNamespace);
        writer.WriteAttributeString("showGridLines", "0");
        writer.WriteAttributeString("workbookViewId", "0");
        if (sheet.FreezeHeader)
        {
            writer.WriteStartElement("pane", SpreadsheetNamespace);
            writer.WriteAttributeString("ySplit", "1");
            writer.WriteAttributeString("topLeftCell", "A2");
            writer.WriteAttributeString("activePane", "bottomLeft");
            writer.WriteAttributeString("state", "frozen");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteStartElement("sheetFormatPr", SpreadsheetNamespace);
        writer.WriteAttributeString("defaultRowHeight", "20");
        writer.WriteEndElement();
        writer.WriteStartElement("cols", SpreadsheetNamespace);
        for (var column = 0; column < columnCount; column++)
        {
            var width = column < sheet.ColumnWidths.Count ? sheet.ColumnWidths[column] : 14;
            writer.WriteStartElement("col", SpreadsheetNamespace);
            writer.WriteAttributeString("min", (column + 1).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("max", (column + 1).ToString(CultureInfo.InvariantCulture));
            writer.WriteAttributeString("width", width.ToString("0.##", CultureInfo.InvariantCulture));
            writer.WriteAttributeString("customWidth", "1");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        writer.WriteStartElement("sheetData", SpreadsheetNamespace);
        for (var rowIndex = 0; rowIndex < sheet.Rows.Count; rowIndex++)
        {
            var row = sheet.Rows[rowIndex];
            writer.WriteStartElement("row", SpreadsheetNamespace);
            writer.WriteAttributeString("r", (rowIndex + 1).ToString(CultureInfo.InvariantCulture));
            if (rowIndex == 0)
            {
                writer.WriteAttributeString("ht", "25");
                writer.WriteAttributeString("customHeight", "1");
            }
            else if (row.Any(cell => cell.StyleIndex == 5))
            {
                var lineCount = row.Where(cell => cell.StyleIndex == 5)
                    .Select(cell => (cell.Text ?? string.Empty).Count(character => character == '\n') + 1)
                    .DefaultIfEmpty(1)
                    .Max();
                var rowHeight = Math.Clamp(16 + lineCount * 20, 40, 360);
                writer.WriteAttributeString("ht", rowHeight.ToString(CultureInfo.InvariantCulture));
                writer.WriteAttributeString("customHeight", "1");
            }

            for (var column = 0; column < row.Count; column++)
            {
                WriteWorksheetCell(writer, row[column], ColumnName(column + 1) + (rowIndex + 1).ToString(CultureInfo.InvariantCulture));
            }

            writer.WriteEndElement();
        }

        writer.WriteEndElement();
        if (sheet.AutoFilter && rowCount > 1)
        {
            writer.WriteStartElement("autoFilter", SpreadsheetNamespace);
            writer.WriteAttributeString("ref", $"A1:{lastCell}");
            writer.WriteEndElement();
        }

        writer.WriteStartElement("pageMargins", SpreadsheetNamespace);
        writer.WriteAttributeString("left", "0.3");
        writer.WriteAttributeString("right", "0.3");
        writer.WriteAttributeString("top", "0.5");
        writer.WriteAttributeString("bottom", "0.5");
        writer.WriteAttributeString("header", "0.2");
        writer.WriteAttributeString("footer", "0.2");
        writer.WriteEndElement();
        writer.WriteStartElement("pageSetup", SpreadsheetNamespace);
        writer.WriteAttributeString("paperSize", "9");
        writer.WriteAttributeString("orientation", columnCount > 5 ? "landscape" : "portrait");
        writer.WriteAttributeString("fitToWidth", "1");
        writer.WriteAttributeString("fitToHeight", "0");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WriteWorksheetCell(XmlWriter writer, WorkbookCell cell, string reference)
    {
        writer.WriteStartElement("c", SpreadsheetNamespace);
        writer.WriteAttributeString("r", reference);
        writer.WriteAttributeString("s", cell.StyleIndex.ToString(CultureInfo.InvariantCulture));
        if (cell.Number is not null)
        {
            writer.WriteElementString("v", SpreadsheetNamespace, cell.Number.Value.ToString("R", CultureInfo.InvariantCulture));
        }
        else
        {
            writer.WriteAttributeString("t", "inlineStr");
            writer.WriteStartElement("is", SpreadsheetNamespace);
            writer.WriteStartElement("t", SpreadsheetNamespace);
            var text = cell.Text ?? string.Empty;
            if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]) || text.Contains('\n')))
            {
                writer.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
            }

            writer.WriteString(text);
            writer.WriteEndElement();
            writer.WriteEndElement();
        }

        writer.WriteEndElement();
    }

    private static string ColumnName(int oneBasedColumn)
    {
        var value = oneBasedColumn;
        var builder = new StringBuilder();
        while (value > 0)
        {
            value--;
            builder.Insert(0, (char)('A' + value % 26));
            value /= 26;
        }

        return builder.ToString();
    }

    private static string NormalizeText(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim();

    private sealed record WorkbookCell(string? Text, double? Number, int StyleIndex);
    private sealed record WorkbookSheet(
        string Name,
        IReadOnlyList<IReadOnlyList<WorkbookCell>> Rows,
        IReadOnlyList<double> ColumnWidths,
        bool FreezeHeader,
        bool AutoFilter);
}
