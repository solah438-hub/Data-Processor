namespace DataProcessor.Workbooks;

public sealed class WorkbookTargets
{
    private readonly Range[] ranges;
    private readonly bool excludeHeader;

    private WorkbookTargets(Range[] ranges, bool excludeHeader)
    {
        this.ranges = ranges;
        this.excludeHeader = excludeHeader;
    }

    public bool Contains(CellAddress address) =>
        (!excludeHeader || address.Row != 1) && Array.Exists(ranges, range => range.Contains(address));

    public static WorkbookTargets Parse(string input, bool excludeHeader)
    {
        var tokens = input.Split([',', ';', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            throw new FormatException("Enter a target such as B, 15 or A2:F200, or select individual cells in the preview.");
        if (tokens.Length > 1024)
            throw new FormatException("Enter up to 1,024 targets. For adjacent cells, use a range.");

        return new WorkbookTargets(Array.ConvertAll(tokens, ParseRange), excludeHeader);
    }

    private static Range ParseRange(string token)
    {
        var ends = token.Split(':', StringSplitOptions.TrimEntries);
        if (ends.Length > 2)
            throw new FormatException("Each target can have at most one colon.");

        var start = ends[0];
        var end = ends[^1];
        if (CellAddress.TryParse(start, out var startCell) && CellAddress.TryParse(end, out var endCell))
            return new Range(startCell, endCell);
        if (CellAddress.TryParseRow(start, out var firstRow) && CellAddress.TryParseRow(end, out var lastRow))
            return new Range(new(firstRow, 1), new(lastRow, CellAddress.LastColumn));

        var firstColumn = CellAddress.ParseColumn(start);
        var lastColumn = CellAddress.ParseColumn(end);
        if (firstColumn > 0 && lastColumn > 0)
            return new Range(new(1, firstColumn), new(CellAddress.LastRow, lastColumn));

        throw new FormatException("Use a column, row, cell, or a range with matching endpoints, such as A2:F200.");
    }

    private readonly record struct Range(CellAddress Start, CellAddress End)
    {
        public bool Contains(CellAddress address) =>
            address.Row >= Math.Min(Start.Row, End.Row) && address.Row <= Math.Max(Start.Row, End.Row) &&
            address.Column >= Math.Min(Start.Column, End.Column) && address.Column <= Math.Max(Start.Column, End.Column);
    }
}
