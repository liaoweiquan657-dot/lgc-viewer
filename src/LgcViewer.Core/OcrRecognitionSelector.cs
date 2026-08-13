using System.Text;
using System.Text.RegularExpressions;

namespace LgcViewer.Core;

public sealed record OcrRecognitionCandidate(
    string Name,
    string Text,
    string TsvText,
    float MeanConfidence,
    IReadOnlyList<OcrDetectedTable> Tables);

public sealed record OcrRecognitionSelection(
    string Text,
    string TsvText,
    float MeanConfidence,
    IReadOnlyList<OcrDetectedTable> Tables,
    string CandidateName,
    bool MergedLines);

public static partial class OcrRecognitionSelector
{
    public static OcrRecognitionSelection Select(
        IReadOnlyList<OcrRecognitionCandidate> candidates,
        int pixelWidth,
        int pixelHeight,
        bool mergeComplementaryLines)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pixelHeight);
        if (candidates.Count == 0)
        {
            throw new ArgumentException("At least one OCR candidate is required.", nameof(candidates));
        }

        var best = candidates
            .OrderByDescending(ScoreCandidate)
            .ThenByDescending(candidate => CountVisibleCharacters(candidate.Text))
            .First();
        var selectedText = NormalizeText(best.Text);
        var selectedConfidence = best.MeanConfidence;
        var mergedLines = false;

        if (mergeComplementaryLines && best.Tables.Count == 0)
        {
            var merged = MergeLines(candidates, pixelWidth, pixelHeight);
            var minimumUsefulLength = Math.Max(4, (int)Math.Floor(CountVisibleCharacters(selectedText) * 0.85));
            if (CountVisibleCharacters(merged.Text) >= minimumUsefulLength &&
                CountCjkCharacters(merged.Text) >= CountCjkCharacters(selectedText))
            {
                selectedText = merged.Text;
                selectedConfidence = merged.MeanConfidence;
                mergedLines = true;
            }
        }

        return new OcrRecognitionSelection(
            selectedText,
            best.TsvText,
            selectedConfidence,
            best.Tables,
            best.Name,
            mergedLines);
    }

    private static double ScoreCandidate(OcrRecognitionCandidate candidate)
    {
        var text = NormalizeText(candidate.Text);
        var visible = CountVisibleCharacters(text);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        var cjk = CountCjkCharacters(text);
        var suspiciousLatin = SuspiciousLatinWordRegex().Matches(text).Count;
        return candidate.MeanConfidence * 100d
            + Math.Min(visible, 600) * 0.18
            + Math.Min(lines, 40) * 0.8
            + Math.Min(cjk, 300) * 0.12
            + Math.Min(candidate.Tables.Count, 4) * 20
            - suspiciousLatin * 1.5;
    }

    private static (string Text, float MeanConfidence) MergeLines(
        IReadOnlyList<OcrRecognitionCandidate> candidates,
        int pixelWidth,
        int pixelHeight)
    {
        var lines = candidates.SelectMany(BuildLines).ToArray();
        if (lines.Length == 0)
        {
            var fallback = candidates.OrderByDescending(ScoreCandidate).First();
            return (NormalizeText(fallback.Text), fallback.MeanConfidence);
        }

        var clusters = new List<List<OcrLineCandidate>>();
        foreach (var line in lines.OrderBy(item => item.Top).ThenBy(item => item.Left))
        {
            var matching = clusters.Where(cluster => cluster.Any(existing => IsSameVisualLine(existing, line))).ToArray();
            if (matching.Length == 0)
            {
                clusters.Add([line]);
                continue;
            }

            var target = matching[0];
            target.Add(line);
            for (var index = 1; index < matching.Length; index++)
            {
                target.AddRange(matching[index]);
                clusters.Remove(matching[index]);
            }
        }

        var selected = clusters
            .Select(cluster => cluster.OrderByDescending(ScoreLine).ThenByDescending(line => line.Text.Length).First())
            .Where(line => IsUsefulLine(line, pixelWidth, pixelHeight))
            .OrderBy(line => line.Top)
            .ThenBy(line => line.Left)
            .ToArray();
        if (selected.Length == 0)
        {
            var fallback = candidates.OrderByDescending(ScoreCandidate).First();
            return (NormalizeText(fallback.Text), fallback.MeanConfidence);
        }

        var text = string.Join('\n', selected.Select(line => NormalizeBullet(line.Text)));
        var weightedConfidence = selected.Sum(line => line.Confidence * Math.Max(1, CountVisibleCharacters(line.Text)))
            / selected.Sum(line => Math.Max(1, CountVisibleCharacters(line.Text)));
        return (NormalizeText(text), (float)Math.Clamp(weightedConfidence / 100d, 0d, 1d));
    }

    private static IEnumerable<OcrLineCandidate> BuildLines(OcrRecognitionCandidate candidate)
    {
        return OcrTableDetector.ParseWords(candidate.TsvText)
            .GroupBy(word => (word.BlockNumber, word.ParagraphNumber, word.LineNumber))
            .Select(group =>
            {
                var words = group.OrderBy(word => word.Left).ToArray();
                return new OcrLineCandidate(
                    JoinWords(words),
                    words.Min(word => word.Left),
                    words.Min(word => word.Top),
                    words.Max(word => word.Right),
                    words.Max(word => word.Bottom),
                    words.Average(word => word.Confidence));
            });
    }

    private static bool IsSameVisualLine(OcrLineCandidate left, OcrLineCandidate right)
    {
        var verticalOverlap = Math.Max(0, Math.Min(left.Bottom, right.Bottom) - Math.Max(left.Top, right.Top));
        var minimumHeight = Math.Max(1, Math.Min(left.Height, right.Height));
        if (verticalOverlap / (double)minimumHeight < 0.40)
        {
            return false;
        }

        var horizontalOverlap = Math.Max(0, Math.Min(left.Right, right.Right) - Math.Max(left.Left, right.Left));
        var minimumWidth = Math.Max(1, Math.Min(left.Width, right.Width));
        var horizontalGap = Math.Max(0, Math.Max(left.Left, right.Left) - Math.Min(left.Right, right.Right));
        return horizontalOverlap / (double)minimumWidth >= 0.20
            || horizontalGap <= Math.Max(left.Height, right.Height) * 0.8;
    }

    private static bool IsUsefulLine(OcrLineCandidate line, int pixelWidth, int pixelHeight)
    {
        var visible = CountVisibleCharacters(line.Text);
        if (visible == 0 || line.Confidence < 20)
        {
            return false;
        }

        var tinyRelativeToPage = line.Height < Math.Max(5, pixelHeight * 0.006)
            && line.Width < pixelWidth * 0.08;
        return !tinyRelativeToPage;
    }

    private static double ScoreLine(OcrLineCandidate line)
    {
        var cjk = CountCjkCharacters(line.Text);
        var letters = line.Text.Count(char.IsLetter);
        var digits = line.Text.Count(char.IsDigit);
        var suspiciousLatin = cjk == 0 ? SuspiciousLatinWordRegex().Matches(line.Text).Count : 0;
        return line.Confidence
            + Math.Min(cjk, 40) * 7
            + Math.Min(letters, 40) * (cjk > 0 ? 1.5 : 0.8)
            + Math.Min(digits, 20)
            - suspiciousLatin * 8;
    }

    private static string JoinWords(IReadOnlyList<OcrWordToken> words)
    {
        var builder = new StringBuilder();
        for (var index = 0; index < words.Count; index++)
        {
            var text = words[index].Text.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0 && NeedsSpace(words[index - 1].Text, text))
            {
                builder.Append(' ');
            }

            builder.Append(text);
        }

        return builder.ToString();
    }

    private static bool NeedsSpace(string previous, string current)
    {
        if (previous.Length == 0 || current.Length == 0)
        {
            return false;
        }

        return !IsCjk(previous[^1]) && !IsCjk(current[0]);
    }

    private static string NormalizeBullet(string text) =>
        LeadingCircleRegex().Replace(text.Trim(), "○ ");

    private static string NormalizeText(string? text) => string.Join('\n',
        (text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0));

    private static int CountVisibleCharacters(string? text) =>
        (text ?? string.Empty).Count(character => !char.IsWhiteSpace(character));

    private static int CountCjkCharacters(string? text) =>
        (text ?? string.Empty).Count(IsCjk);

    private static bool IsCjk(char character) =>
        character is >= '\u3400' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';

    [GeneratedRegex(@"\b[A-Z]{3,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex SuspiciousLatinWordRegex();

    [GeneratedRegex(@"^(?:O|0|〇|○|●|◯)\s+(?=[\u3400-\u9FFF])", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingCircleRegex();

    private sealed record OcrLineCandidate(
        string Text,
        int Left,
        int Top,
        int Right,
        int Bottom,
        double Confidence)
    {
        public int Width => Math.Max(1, Right - Left);
        public int Height => Math.Max(1, Bottom - Top);
    }
}
