using System.Text;
using XTerm.Buffer;

namespace UnoTerminal.FE.Input;

public sealed class TerminalSelection
{
    private BufferLine? _anchorLine;
    private BufferLine? _activeLine;
    private int _anchorColumn;
    private int _activeColumn;

    public bool HasSelection => _anchorLine is not null
        && _activeLine is not null
        && (!ReferenceEquals(_anchorLine, _activeLine) || _anchorColumn != _activeColumn);

    public void Begin(BufferLine line, int column)
    {
        ArgumentNullException.ThrowIfNull(line);
        _anchorLine = line;
        _activeLine = line;
        _anchorColumn = NormalizeColumn(line, column);
        _activeColumn = _anchorColumn;
    }

    public void Extend(BufferLine line, int column)
    {
        if (_anchorLine is null)
        {
            Begin(line, column);
            return;
        }

        ArgumentNullException.ThrowIfNull(line);
        _activeLine = line;
        _activeColumn = NormalizeColumn(line, column);
    }

    public void Clear()
    {
        _anchorLine = null;
        _activeLine = null;
    }

    public bool TryGetRange(TerminalBuffer buffer, out TerminalSelectionRange range)
    {
        range = default;
        if (!HasSelection
            || !TryFindLine(buffer, _anchorLine!, out var anchorRow)
            || !TryFindLine(buffer, _activeLine!, out var activeRow))
        {
            return false;
        }

        var anchor = new TerminalSelectionPoint(anchorRow, _anchorColumn);
        var active = new TerminalSelectionPoint(activeRow, _activeColumn);
        range = anchor.CompareTo(active) <= 0
            ? new TerminalSelectionRange(anchor, active)
            : new TerminalSelectionRange(active, anchor);
        return true;
    }

    public string GetText(TerminalBuffer buffer)
    {
        if (!TryGetRange(buffer, out var range))
        {
            return string.Empty;
        }

        var result = new StringBuilder();
        for (var row = range.Start.Row; row <= range.End.Row; row++)
        {
            var line = buffer.Lines[row];
            if (line is null)
            {
                continue;
            }

            if (range.GetColumns(row) is not { } columns)
            {
                continue;
            }

            var rowText = new StringBuilder();
            var end = Math.Min(columns.End, line.Length - 1);
            for (var column = columns.Start; column <= end; column++)
            {
                var cell = line[column];
                if (cell.Width != 0)
                {
                    rowText.Append(cell.Content);
                }
            }

            if (row > range.Start.Row && buffer.Lines[row - 1]?.IsWrapped != true)
            {
                result.Append('\n');
            }

            result.Append(rowText.ToString().TrimEnd());
        }

        return result.ToString();
    }

    private static bool TryFindLine(TerminalBuffer buffer, BufferLine line, out int row)
    {
        for (var i = 0; i < buffer.Lines.Length; i++)
        {
            if (ReferenceEquals(buffer.Lines[i], line))
            {
                row = i;
                return true;
            }
        }

        row = -1;
        return false;
    }

    private static int NormalizeColumn(BufferLine line, int column)
    {
        column = Math.Clamp(column, 0, Math.Max(0, line.Length - 1));
        while (column > 0 && line[column].Width == 0)
        {
            column--;
        }

        return column;
    }
}

public readonly record struct TerminalSelectionPoint(int Row, int Column) : IComparable<TerminalSelectionPoint>
{
    public int CompareTo(TerminalSelectionPoint other)
    {
        var rowOrder = Row.CompareTo(other.Row);
        return rowOrder != 0 ? rowOrder : Column.CompareTo(other.Column);
    }
}

public readonly record struct TerminalSelectionRange(TerminalSelectionPoint Start, TerminalSelectionPoint End)
{
    public (int Start, int End)? GetColumns(int row)
    {
        if (row < Start.Row || row > End.Row)
        {
            return null;
        }

        return row switch
        {
            var value when value == Start.Row && value == End.Row => (Start.Column, End.Column),
            var value when value == Start.Row => (Start.Column, int.MaxValue),
            var value when value == End.Row => (0, End.Column),
            _ => (0, int.MaxValue),
        };
    }
}
