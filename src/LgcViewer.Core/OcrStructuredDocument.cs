using System.Globalization;
using System.Text;

namespace LgcViewer.Core;

public sealed record OcrWordToken(
    int BlockNumber,
    int ParagraphNumber,
    int LineNumber,
    int WordNumber,
    int Left,
    int Top,
    int Width,
    int Height,
    float Confidence,
    string Text)
{
    public int Right => checked(Left + Width);
    public int Bottom => checked(Top + Height);
    public double CenterX => Left + Width / 2d;
    public double CenterY => Top + Height / 2d;
}

public sealed record OcrTableRow(IReadOnlyList<string> Cells);

public sealed record OcrDetectedTable(
    int TableNumber,
    int Top,
    int Bottom,
    IReadOnlyList<OcrTableRow> Rows)
{
    public int ColumnCount => Rows.Count == 0 ? 0 : Rows.Max(row => row.Cells.Count);
}

public sealed record OcrStructuredPage(
    string SourceName,
    int PageNumber,
    string Text,
    int PixelWidth,
    int PixelHeight,
    float MeanConfidence,
    IReadOnlyList<OcrDetectedTable> Tables);

public sealed record OcrStructuredDocument(IReadOnlyList<OcrStructuredPage> Pages)
{
    public int TotalTableCount => Pages.Sum(page => page.Tables.Count);
}

public static class OcrTableDetector
{
    private const int MinimumTableRows = 3;
    private const int MaximumTableColumns = 12;

    public static IReadOnlyList<OcrDetectedTable> Detect(string? tsvText, int pixelWidth, int pixelHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        var words = ParseWords(tsvText);
        if (words.Count < 6)
        {
            return [];
        }

        var medianHeight = Median(words.Select(word => (double)word.Height));
        var rows = ClusterRows(words, medianHeight);
        var cellGap = Math.Max(pixelWidth * 0.015, medianHeight * 1.35);
        var rowGap = Math.Max(pixelHeight * 0.015, medianHeight * 5.0);
        var candidates = rows.Select(row => new CandidateRow(row, SplitIntoCells(row.Words, cellGap))).ToArray();
        var groups = new List<List<CandidateRow>>();
        var current = new List<CandidateRow>();
        foreach (var candidate in candidates)
        {
            var hasColumns = candidate.Cells.Count is >= 2 and <= MaximumTableColumns;
            var closeToPrevious = current.Count == 0 || candidate.Row.Top - current[^1].Row.Bottom <= rowGap;
            if (hasColumns && closeToPrevious)
            {
                current.Add(candidate);
                continue;
            }

            AddCandidateGroup(groups, current);
            current = [];
            if (hasColumns)
            {
                current.Add(candidate);
            }
        }

        AddCandidateGroup(groups, current);
        var tables = new List<OcrDetectedTable>();
        foreach (var group in groups)
        {
            var table = BuildTable(group, tables.Count + 1);
            if (table is not null)
            {
                tables.Add(table);
            }
        }

        return tables;
    }

    public static IReadOnlyList<OcrWordToken> ParseWords(string? tsvText)
    {
        if (string.IsNullOrWhiteSpace(tsvText))
        {
            return [];
        }

        var results = new List<OcrWordToken>();
        foreach (var rawLine in tsvText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(rawLine) || rawLine.StartsWith("level\t", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var values = rawLine.Split('\t', 12, StringSplitOptions.None);
            if (values.Length < 12 || !int.TryParse(values[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var level) || level != 5)
            {
                continue;
            }

            if (!TryInt(values[2], out var block) || !TryInt(values[3], out var paragraph) ||
                !TryInt(values[4], out var line) || !TryInt(values[5], out var word) ||
                !TryInt(values[6], out var left) || !TryInt(values[7], out var top) ||
                !TryInt(values[8], out var width) || !TryInt(values[9], out var height) ||
                width <= 0 || height <= 0 || string.IsNullOrWhiteSpace(values[11]))
            {
                continue;
            }

            _ = float.TryParse(values[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var confidence);
            results.Add(new OcrWordToken(
                block,
                paragraph,
                line,
                word,
                left,
                top,
                width,
                height,
                confidence,
                values[11].Trim()));
        }

        return results;
    }

    private static bool TryInt(string value, out int result) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);

    private static IReadOnlyList<GeometryRow> ClusterRows(IReadOnlyList<OcrWordToken> words, double medianHeight)
    {
        var rows = new List<GeometryRow>();
        foreach (var word in words.OrderBy(item => item.Top).ThenBy(item => item.Left))
        {
            GeometryRow? best = null;
            var bestDistance = double.MaxValue;
            foreach (var row in rows)
            {
                var overlap = Math.Max(0, Math.Min(row.Bottom, word.Bottom) - Math.Max(row.Top, word.Top));
                var minimumHeight = Math.Max(1, Math.Min(row.Height, word.Height));
                var centerDistance = Math.Abs(row.CenterY - word.CenterY);
                if (overlap / minimumHeight < 0.40 && centerDistance > Math.Max(medianHeight * 0.65, word.Height * 0.65))
                {
                    continue;
                }

                if (centerDistance < bestDistance)
                {
                    best = row;
                    bestDistance = centerDistance;
                }
            }

            if (best is null)
            {
                rows.Add(new GeometryRow(word));
            }
            else
            {
                best.Add(word);
            }
        }

        return rows.OrderBy(row => row.Top).ThenBy(row => row.Left).ToArray();
    }

    private static IReadOnlyList<CellGroup> SplitIntoCells(IReadOnlyList<OcrWordToken> words, double gapThreshold)
    {
        var sorted = words.OrderBy(word => word.Left).ToArray();
        if (sorted.Length == 0)
        {
            return [];
        }

        var groups = new List<CellGroup>();
        var current = new CellGroup(sorted[0]);
        groups.Add(current);
        for (var index = 1; index < sorted.Length; index++)
        {
            var word = sorted[index];
            if (word.Left - current.Right > gapThreshold)
            {
                current = new CellGroup(word);
                groups.Add(current);
            }
            else
            {
                current.Add(word);
            }
        }

        return groups;
    }

    private static void AddCandidateGroup(List<List<CandidateRow>> groups, List<CandidateRow> candidate)
    {
        if (candidate.Count >= MinimumTableRows)
        {
            groups.Add(candidate);
        }
    }

    private static OcrDetectedTable? BuildTable(IReadOnlyList<CandidateRow> rows, int tableNumber)
    {
        if (rows.Count < MinimumTableRows)
        {
            return null;
        }

        var columnCount = rows
            .GroupBy(row => row.Cells.Count)
            .Where(group => group.Key is >= 2 and <= MaximumTableColumns)
            .OrderByDescending(group => group.Count())
            .ThenByDescending(group => group.Key)
            .Select(group => group.Key)
            .FirstOrDefault();
        if (columnCount < 2)
        {
            return null;
        }

        var exactRows = rows.Where(row => row.Cells.Count == columnCount).ToArray();
        if (exactRows.Length < MinimumTableRows || exactRows.Length < Math.Ceiling(rows.Count * 0.60))
        {
            return null;
        }

        var boundaries = new double[columnCount - 1];
        for (var column = 0; column < boundaries.Length; column++)
        {
            var leftEdge = Median(exactRows.Select(row => (double)row.Cells[column].Right));
            var rightEdge = Median(exactRows.Select(row => (double)row.Cells[column + 1].Left));
            boundaries[column] = (leftEdge + rightEdge) / 2d;
        }

        var mappedRows = new List<OcrTableRow>();
        foreach (var row in rows)
        {
            var columns = Enumerable.Range(0, columnCount).Select(_ => new List<OcrWordToken>()).ToArray();
            foreach (var word in row.Row.Words.OrderBy(item => item.Left))
            {
                var column = 0;
                while (column < boundaries.Length && word.CenterX >= boundaries[column])
                {
                    column++;
                }

                columns[column].Add(word);
            }

            var cells = columns.Select(JoinWords).ToArray();
            if (cells.Count(cell => !string.IsNullOrWhiteSpace(cell)) >= 2)
            {
                mappedRows.Add(new OcrTableRow(cells));
            }
        }

        if (mappedRows.Count < MinimumTableRows)
        {
            return null;
        }

        return new OcrDetectedTable(
            tableNumber,
            rows.Min(row => row.Row.Top),
            rows.Max(row => row.Row.Bottom),
            mappedRows);
    }

    private static string JoinWords(IEnumerable<OcrWordToken> words)
    {
        var sorted = words.OrderBy(word => word.Left).ToArray();
        var builder = new StringBuilder();
        for (var index = 0; index < sorted.Length; index++)
        {
            var value = sorted[index].Text.Trim();
            if (value.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0 && NeedsSpace(builder[^1], value[0]))
            {
                builder.Append(' ');
            }

            builder.Append(value);
        }

        return builder.ToString();
    }

    private static bool NeedsSpace(char previous, char current) =>
        IsAsciiWord(previous) && IsAsciiWord(current);

    private static bool IsAsciiWord(char character) =>
        character <= 127 && (char.IsLetterOrDigit(character) || character is '.' or '%' or '-' or '_' or '$');

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        if (sorted.Length == 0)
        {
            return 0;
        }

        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 0 ? (sorted[middle - 1] + sorted[middle]) / 2d : sorted[middle];
    }

    private sealed class GeometryRow
    {
        private readonly List<OcrWordToken> _words;

        public GeometryRow(OcrWordToken word)
        {
            _words = [word];
            Recalculate();
        }

        public IReadOnlyList<OcrWordToken> Words => _words;
        public int Left { get; private set; }
        public int Top { get; private set; }
        public int Right { get; private set; }
        public int Bottom { get; private set; }
        public int Height => Bottom - Top;
        public double CenterY => Top + Height / 2d;

        public void Add(OcrWordToken word)
        {
            _words.Add(word);
            Recalculate();
        }

        private void Recalculate()
        {
            Left = _words.Min(word => word.Left);
            Top = _words.Min(word => word.Top);
            Right = _words.Max(word => word.Right);
            Bottom = _words.Max(word => word.Bottom);
        }
    }

    private sealed class CellGroup
    {
        private readonly List<OcrWordToken> _words;

        public CellGroup(OcrWordToken word)
        {
            _words = [word];
            Left = word.Left;
            Right = word.Right;
        }

        public int Left { get; private set; }
        public int Right { get; private set; }
        public double CenterX => (Left + Right) / 2d;

        public void Add(OcrWordToken word)
        {
            _words.Add(word);
            Left = Math.Min(Left, word.Left);
            Right = Math.Max(Right, word.Right);
        }
    }

    private sealed record CandidateRow(GeometryRow Row, IReadOnlyList<CellGroup> Cells);
}
