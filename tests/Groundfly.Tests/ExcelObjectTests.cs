using Groundfly.Core;
using Groundfly.Windows;

// A minimal late-bound test double. The COM process is never constructed here.
// Excel's Value2 returns a one-based two-dimensional array. Series.Values is
// a one-dimensional array. Use both so accidental zero-based indexing fails.
static class ExcelObjectTests
{
    public static void Run(Action<bool, string> check)
    {
        var app = new Model();
        var target = app.Connect();
        var initial = new Chart();
        target.Verify(initial);
        var first = initial.With(new MonthEdit(3, 280));
        target.Update(initial, first, default);
        var next = first.With(new MonthEdit(3, 260));
        target.Update(first, next, default);
        var revised = next.With(Target.Bar).With(Target.Right).With(Target.Orange);
        target.Update(next, revised, default);
        check(app.Writes.SequenceEqual(["C7=280", "C7=260"]) && app.Data.Sum() == 1371 && app.ChartType == 51 &&
            app.Legend.Position == -4152 && app.Series.Format.Fill.ForeColor.RGB == 0x2474E1,
            "Excel object model writes only C7, changes chart and verifies amount, total, legend and color");
        target.Update(revised, revised, default);
        check(app.Writes.Count == 2, "identical state performs no further writes");
        target.Update(revised, initial, default);
        check(app.Writes.SequenceEqual(["C7=280", "C7=260", "C7=151"]) && app.ChartType == 65 &&
            app.Legend.Position == -4107 && app.Series.MarkerForegroundColor == 0xDF6534 &&
            app.Series.MarkerBackgroundColor == 0xDF6534, "switch back to a line with markers and restore initial data");

        foreach (var reason in new[] { "new book", "renamed book", "saved", "sheet", "protected", "value", "formula", "sum",
            "chart", "series", "color", "cancel", "mixed formula", "chart count", "legend" })
        {
            var test = new Model();
            var link = test.Connect();
            using var cancel = new CancellationTokenSource();
            switch (reason)
            {
                case "new book": test.Count++; break;
                case "renamed book": test.Book.Name = "Other"; break;
                case "saved": test.Book.Path = "private"; break;
                case "sheet": test.Sheet.Name = "other"; break;
                case "protected": test.Sheet.ProtectContents = true; break;
                case "value": test.Data[1]++; break;
                case "formula": test.Formula = "=0"; break;
                case "sum": test.Extra = 1; break;
                case "chart": test.ChartType = 51; break;
                case "series": test.Series.Stale = true; break;
                case "color": test.Series.Format.Line.ForeColor.RGB = 123; break;
                case "cancel": cancel.Cancel(); break;
                case "mixed formula": test.Sheet.HasFormula = null; break;
                case "chart count": test.Sheet.Objects.Count++; break;
                case "legend": test.Legend.Position = -4152; break;
            }
            bool stopped = false;
            try { link.Update(initial, first, cancel.Token); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { stopped = true; }
            check(stopped && test.Writes.Count == 0, "Excel preflight prevents writes on " + reason);
        }

        var ignored = new Model { IgnoreWrite = true };
        bool unverified = false;
        try { ignored.Connect().Update(initial, next, default); }
        catch (InvalidOperationException) { unverified = true; }
        check(unverified && ignored.Writes.Count == 1 && ignored.Data[2] == 151, "detect ignored writes without retry");
    }

    internal sealed class Collection { public int Count { get; set; } = 1; }
    internal sealed class Workbook
    {
        public string Name { get; set; } = "Sample1";
        public string Path { get; set; } = "";
        public Collection Worksheets { get; } = new();
    }
    internal sealed class Model
    {
        public int[] Data = MonthlySeries.Sample.Values;
        public List<string> Writes { get; } = [];
        public bool IgnoreWrite;
        public int Extra;
        public string Formula { get; set; } = "=SUM(C5:C10)";
        public Workbook Book { get; } = new();
        public SheetModel Sheet { get; }
        public int Count { get; set; } = 1;
        public int ChartType { get; set; } = 4;
        public bool HasLegend { get; set; } = true;
        public LegendModel Legend { get; } = new();
        public SeriesModel Series { get; }
        public Container Parent { get; }
        public Collection SeriesCollection() => new();
        public SeriesModel SeriesCollection(int index) => index == 1 ? Series : throw new ArgumentException();
        public Model() { Sheet = new(this); Series = new(this); Parent = new(Sheet); }
        public ExcelChartTarget Connect() => new(this, Book, Sheet, this);
    }

    internal sealed record Container(SheetModel Parent);
    internal sealed class LegendModel { public int Position { get; set; } = -4107; }
    internal sealed class ColorModel { public int RGB { get; set; } = 0xDF6534; }
    internal sealed class BrushModel { public ColorModel ForeColor { get; } = new(); }
    internal sealed class FormatModel
    {
        public BrushModel Line { get; } = new();
        public BrushModel Fill { get; } = new();
    }
    internal sealed class SeriesModel(Model model)
    {
        public FormatModel Format { get; } = new();
        public int MarkerForegroundColor { get; set; }
        public int MarkerBackgroundColor { get; set; }
        public bool Stale;
        public Array Values => model.Data.Select(i => (double)(i + (Stale ? 1 : 0))).ToArray();
    }
    internal sealed class SheetModel(Model model)
    {
        public string Name { get; set; } = "月报";
        public bool ProtectContents { get; set; }
        public bool? HasFormula { get; set; } = false;
        public Workbook Parent => model.Book;
        public Collection Objects { get; } = new();
        public Collection ChartObjects() => Objects;
        public SheetModel Range => this;
        public Cell this[string address] => new(model, address);
    }
    internal sealed class Cell(Model model, string address)
    {
        public object? HasFormula => model.Sheet.HasFormula;
        public string Formula => model.Formula;
        public object Value2
        {
            get
            {
                if (address == "C12") return (double)(model.Data.Sum() + model.Extra);
                if (address != "C5:C10") return (double)model.Data[int.Parse(address[1..]) - 5];
                var result = Array.CreateInstance(typeof(object), [6, 1], [1, 1]);
                for (int i = 0; i < 6; i++) result.SetValue((double)model.Data[i], i + 1, 1);
                return result;
            }
            set
            {
                model.Writes.Add($"{address}={value}");
                if (!model.IgnoreWrite) model.Data[int.Parse(address[1..]) - 5] = (int)value;
            }
        }
    }
}
