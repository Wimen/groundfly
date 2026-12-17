using System.Text.RegularExpressions;

namespace Groundfly.Core;

public static partial class BoardHistory
{
    const int N = IntersectionGrid.Lines, Count=N*N;

    // On this site a result dialog covers the grid. The accessible move
    // history is therefore the only way to verify the exact last stone.
    // Rebuild the game up to that stone and compare it with the previous
    // visual observation. A resignation alone does not imply five in a row.
    [GeneratedRegex(@"([1-9][0-9]{0,2})\s*\.\s*([A-O](?:1[0-5]|[1-9]))\s*\((Black|White)\)")]
    private static partial Regex LogRow();

    public static BoardPoint? ClosingMove(IntersectionGrid before, string? history, char winner)
    {
        if (before.Size!=N || before.Cells.Length!=Count || history is not { Length: >0 and <= 32000 } ||
            winner is not ('B' or 'W')) return null;
        int count=before.Cells.Count(c=>c!='.');
        var rows=LogRow().Matches(history);
        if (rows.Count!=count+1 || count<8 || count>=Count) return null;
        char[] grid=new string('.',Count).ToCharArray();
        for (int i=0; i<rows.Count; i++)
        {
            var row=rows[i].Groups;
            var side=i%2==0 ? 'B' : 'W';
            if (row[1].Value!=(i+1).ToString(System.Globalization.CultureInfo.InvariantCulture) ||
                row[3].Value[0]!=side || BoardPoint.Parse(row[2].Value) is not { } cell || grid[cell.Index]!='.')
                return null;
            if (i==count)
            {
                return side==winner && new string(grid)==before.Cells ? cell : null;
            }
            grid[cell.Index]=side;
        }
        return null;
    }
}
