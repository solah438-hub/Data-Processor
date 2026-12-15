using System.Globalization;

namespace DataProcessor.Workbooks;

public readonly record struct CellAddress(int Row, int Column)
{
    public const int LastRow = 1_048_576;
    public const int LastColumn = 16_384;

    public static bool TryParse(string? input, out CellAddress address)
    {
        address = default;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var split = 0;
        while (split < input.Length && char.IsAsciiLetter(input[split]))
            split++;

        var column = ParseColumn(input.AsSpan(0, split));
        if (column == 0 || !TryParseRow(input.AsSpan(split), out var row))
            return false;

        address = new CellAddress(row, column);
        return true;
    }

    internal static int ParseColumn(ReadOnlySpan<char> text)
    {
        if (text.Length is < 1 or > 3)
            return 0;

        var result = 0;
        foreach (var character in text)
        {
            var digit = char.ToUpperInvariant(character) - 'A' + 1;
            if (!char.IsAsciiLetter(character))
                return 0;
            result = result * 26 + digit;
        }

        return result <= LastColumn ? result : 0;
    }

    internal static bool TryParseRow(ReadOnlySpan<char> text, out int row) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out row) && row is >= 1 and <= LastRow;

    public static string ColumnName(int column)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(column, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(column, LastColumn);
        Span<char> letters = stackalloc char[3];
        var offset = letters.Length;
        while (column > 0)
        {
            column--;
            letters[--offset] = (char)('A' + column % 26);
            column /= 26;
        }

        return new string(letters[offset..]);
    }

    public override string ToString() => $"{ColumnName(Column)}{Row.ToString(CultureInfo.InvariantCulture)}";
}
