using Groundfly.Core;

namespace Groundfly.Windows;

// Kept separate so the exact typed chart operations and readback checks can
// also run against a small, deterministic Excel object model in the test suite.
internal sealed class ExcelChartTarget(object books, object workbook, object worksheet, object nativeChart)
{
    const int Column = 51, Line = 4, LineMarkers = 65, Bottom = -4107, Right = -4152;
    readonly dynamic collection = books, book = workbook, sheet = worksheet, plot = nativeChart;
    readonly string name = (string)((dynamic)workbook).Name;

    static int OleColor(Target target)
    {
        int rgb = Convert.ToInt32(ChartWorkbook.Accent(target), 16);
        return (rgb & 0xff) << 16 | rgb & 0xff00 | rgb >> 16;
    }

    void CheckSession()
    {
        if ((int)collection.Count != 1 || (string)book.Name != name || (string)book.Path != "" ||
            (int)book.Worksheets.Count != 1 || (string)sheet.Name != "月报" ||
            (int)sheet.ChartObjects().Count != 1 || (bool)sheet.ProtectContents ||
            (string)sheet.Parent.Name != name || (string)plot.Parent.Parent.Name != "月报")
            throw new InvalidOperationException("The example workbook changed.");
    }

    public void Verify(Chart state)
    {
        CheckSession();
        dynamic inputs = sheet.Range["C5:C10"];
        if ((object)inputs.HasFormula is not false || (object)inputs.Value2 is not Array values ||
            values.Rank != 2 || values.GetLength(0) != 6 || values.GetLength(1) != 1)
            throw new InvalidOperationException("Unexpected series.");
        for (int i = 0; i < 6; i++)
            if (values.GetValue(values.GetLowerBound(0) + i, values.GetLowerBound(1)) is not double n || n != state.Series[i + 1])
                throw new InvalidOperationException("A value changed.");
        dynamic total = sheet.Range["C12"];
        if ((string)total.Formula != "=SUM(C5:C10)" || (double)total.Value2 != state.Series.Total)
            throw new InvalidOperationException("The total changed.");
        int kind = (int)plot.ChartType;
        if ((state.Kind == Target.Bar ? kind != Column : kind is not (Line or LineMarkers)) ||
            !(bool)plot.HasLegend || (int)plot.Legend.Position != (state.Legend == Target.Bottom ? Bottom : Right) ||
            (int)plot.SeriesCollection().Count != 1)
            throw new InvalidOperationException("The chart changed.");
        dynamic series = plot.SeriesCollection(1);
        int color = state.Kind == Target.Bar ? (int)series.Format.Fill.ForeColor.RGB : (int)series.Format.Line.ForeColor.RGB;
        if ((color & 0xffffff) != OleColor(state.Color)) throw new InvalidOperationException("The color changed.");
        if ((object)series.Values is not Array plotted || plotted.Length != 6 ||
            !(plotted.Rank == 1 || plotted.Rank == 2 && (plotted.GetLength(0) == 1 || plotted.GetLength(1) == 1)))
            throw new InvalidOperationException("Unexpected chart data.");
        int month = 1;
        foreach (object? value in plotted)
            if (value == null || Convert.ToDouble(value) != state.Series[month++])
                throw new InvalidOperationException("The chart does not match the data.");
    }

    public void Update(Chart previous, Chart next, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Verify(previous);
        for (int month = 1; month <= 6; month++)
        {
            if (previous.Series[month] == next.Series[month]) continue;
            CheckSession();
            dynamic cell = sheet.Range[$"C{month + 4}"];
            if ((double)cell.Value2 != previous.Series[month] || (object)cell.HasFormula is not false)
                throw new InvalidOperationException("Cell changed before writing.");
            token.ThrowIfCancellationRequested();
            cell.Value2 = next.Series[month];
        }
        if (previous.Kind != next.Kind)
        {
            token.ThrowIfCancellationRequested();
            plot.ChartType = next.Kind == Target.Bar ? Column : LineMarkers;
        }
        if (previous.Legend != next.Legend || previous.Kind != next.Kind)
        {
            token.ThrowIfCancellationRequested();
            plot.HasLegend = true;
            token.ThrowIfCancellationRequested();
            plot.Legend.Position = next.Legend == Target.Bottom ? Bottom : Right;
        }
        if (previous.Color != next.Color || previous.Kind != next.Kind)
        {
            dynamic series = plot.SeriesCollection(1);
            int ole = OleColor(next.Color);
            token.ThrowIfCancellationRequested();
            if (next.Kind == Target.Bar) series.Format.Fill.ForeColor.RGB = ole;
            else
            {
                series.Format.Line.ForeColor.RGB = ole;
                token.ThrowIfCancellationRequested();
                series.MarkerForegroundColor = ole;
                token.ThrowIfCancellationRequested();
                series.MarkerBackgroundColor = ole;
            }
        }
        token.ThrowIfCancellationRequested();
        Verify(next);
    }
}
