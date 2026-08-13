using System.Globalization;

namespace LgcViewer.Core;

/// <summary>
/// Compares text in the same human-friendly way as a file browser: digit runs
/// are treated as numbers, so "2" sorts before "10".
/// </summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static NaturalStringComparer CurrentCultureIgnoreCase { get; } = new();

    private NaturalStringComparer()
    {
    }

    public int Compare(string? left, string? right)
    {
        if (ReferenceEquals(left, right))
        {
            return 0;
        }

        if (left is null)
        {
            return -1;
        }

        if (right is null)
        {
            return 1;
        }

        var leftIndex = 0;
        var rightIndex = 0;
        while (leftIndex < left.Length && rightIndex < right.Length)
        {
            var leftIsDigit = char.IsDigit(left[leftIndex]);
            var rightIsDigit = char.IsDigit(right[rightIndex]);
            if (leftIsDigit && rightIsDigit)
            {
                var result = CompareDigitRuns(left, ref leftIndex, right, ref rightIndex);
                if (result != 0)
                {
                    return result;
                }

                continue;
            }

            var leftEnd = FindRunEnd(left, leftIndex, digits: false);
            var rightEnd = FindRunEnd(right, rightIndex, digits: false);
            if (leftIsDigit != rightIsDigit)
            {
                // One side starts with a number and the other with ordinary text.
                // Compare the next single character using the same culture rules.
                leftEnd = leftIndex + 1;
                rightEnd = rightIndex + 1;
            }

            var textResult = CultureInfo.CurrentCulture.CompareInfo.Compare(
                left,
                leftIndex,
                leftEnd - leftIndex,
                right,
                rightIndex,
                rightEnd - rightIndex,
                CompareOptions.IgnoreCase);
            if (textResult != 0)
            {
                return textResult;
            }

            leftIndex = leftEnd;
            rightIndex = rightEnd;
        }

        return left.Length.CompareTo(right.Length);
    }

    private static int CompareDigitRuns(
        string left,
        ref int leftIndex,
        string right,
        ref int rightIndex)
    {
        var leftEnd = FindRunEnd(left, leftIndex, digits: true);
        var rightEnd = FindRunEnd(right, rightIndex, digits: true);
        var leftSignificant = SkipLeadingZeros(left, leftIndex, leftEnd);
        var rightSignificant = SkipLeadingZeros(right, rightIndex, rightEnd);
        var leftLength = leftEnd - leftSignificant;
        var rightLength = rightEnd - rightSignificant;

        var result = leftLength.CompareTo(rightLength);
        if (result == 0)
        {
            for (var offset = 0; offset < leftLength; offset++)
            {
                result = left[leftSignificant + offset].CompareTo(right[rightSignificant + offset]);
                if (result != 0)
                {
                    break;
                }
            }
        }

        if (result == 0)
        {
            // Keep equivalent values deterministic: "2" sorts before "02".
            result = (leftEnd - leftIndex).CompareTo(rightEnd - rightIndex);
        }

        leftIndex = leftEnd;
        rightIndex = rightEnd;
        return result;
    }

    private static int FindRunEnd(string value, int start, bool digits)
    {
        var index = start;
        while (index < value.Length && char.IsDigit(value[index]) == digits)
        {
            index++;
        }

        return index;
    }

    private static int SkipLeadingZeros(string value, int start, int end)
    {
        var index = start;
        while (index < end && value[index] == '0')
        {
            index++;
        }

        return index;
    }
}
