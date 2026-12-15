using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Spreadsheet;
using Groundfly.Core;
using Charts = DocumentFormat.OpenXml.Drawing.Charts;

static class WorkbookTests
{
    public static void Run(Action<bool, string> check)
    {
        foreach (var type in new[] { Target.Line, Target.Bar })
        foreach (var position in new[] { Target.Right, Target.Bottom })
        foreach (var color in new[] { Target.Orange, Target.Blue })
        {
            using var stream = new MemoryStream();
            var state = new Chart(type, position, color);
            if (color == Target.Orange) state = state.With(new MonthEdit(3, 280)).With(new MonthEdit(3, 260));
            ChartWorkbook.Write(stream, state);
            stream.Position = 0;
            using var file = SpreadsheetDocument.Open(stream, false);
            var errors = new OpenXmlValidator().Validate(file).Take(4).ToArray();
            if (errors.Length != 0)
                throw new InvalidDataException(string.Join(Environment.NewLine, errors.Select(e => e.Path?.XPath + " " + e.Description)));
            var sheet = file.WorkbookPart!.WorksheetParts.Single();
            var cells = sheet.Worksheet!.Descendants<Cell>().ToDictionary(c => c.CellReference!.Value!);
            var plot = sheet.DrawingsPart!.ChartParts.Single().ChartSpace!;
            var refRange = plot.Descendants<Charts.NumberReference>().Single();
            var series = refRange.Descendants<Charts.NumericValue>().Select(v => int.Parse(v.Text)).ToArray();
            check(plot.Descendants<Charts.BarChart>().Count() == (type == Target.Bar ? 1 : 0) &&
                plot.Descendants<Charts.LineChart>().Count() == (type == Target.Line ? 1 : 0) &&
                plot.Descendants<Charts.LegendPosition>().Single().Val!.Value ==
                    (position == Target.Right ? Charts.LegendPositionValues.Right : Charts.LegendPositionValues.Bottom) &&
                plot.OuterXml.Contains(ChartWorkbook.Accent(color), StringComparison.Ordinal) &&
                refRange.Formula!.Text == "'月报'!$C$5:$C$10" &&
                series.SequenceEqual(state.Series.Values) &&
                series[2] == (color == Target.Orange ? 260 : 151) &&
                series.SequenceEqual(Enumerable.Range(5, 6).Select(n => int.Parse(cells["C" + n].CellValue!.Text))) &&
                cells["C12"].CellFormula!.Text == "SUM(C5:C10)" &&
                int.Parse(cells["C12"].CellValue!.Text) == series.Sum() &&
                file.WorkbookPart.VbaProjectPart == null && !file.WorkbookPart.ExternalRelationships.Any(),
                $"Open XML workbook and native series {type}/{position}/{color}");
        }
    }
}
