namespace UnoTerminal.Contracts;

public readonly record struct TerminalSize(int Cols, int Rows)
{
    public static TerminalSize Default => new(80, 24);
}
