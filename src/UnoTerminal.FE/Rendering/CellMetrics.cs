namespace UnoTerminal.FE.Rendering;

public sealed record CellMetrics(
    float CellWidth,
    float CellHeight,
    float BaselineOffset,
    float UnderlinePosition,
    float UnderlineThickness,
    int CellWidthPixels,
    int CellHeightPixels);
