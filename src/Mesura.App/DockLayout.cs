namespace Mesura.App;

/// <summary>Whether the command dock takes one row or two (MainWindow arranges it; the arithmetic is here so it can be tested without a window).</summary>
public static class DockLayout
{
    /// <summary>The one-row dock needs about 900 DIP at compact size (page icons, the action's summary and button, the access glyph).</summary>
    public const double StackBelow = 940;

    /// <summary>
    /// Two rows below <see cref="StackBelow"/>, and also where the open page's buttons would not fit beside the page icons and the access state: how wide they are depends on the
    /// language, on the page and on what is on offer (Update all), so a fixed width alone cut the last button off. A layout pixel of rounding is not an overflow.
    /// </summary>
    /// <param name="window">The window's width.</param>
    /// <param name="inner">The width inside the dock.</param>
    /// <param name="pages">What the page icons need.</param>
    /// <param name="access">What the access state needs.</param>
    /// <param name="actions">What the page's buttons need with their margins, 0 for a page with none.</param>
    public static bool TwoRows(double window, double inner, double pages, double access, double actions) =>
        window < StackBelow || (actions > 0 && pages + access + actions > inner + 1);
}
