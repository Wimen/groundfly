using System.Text.RegularExpressions;

namespace Groundfly.Core;

// The invitation names Groundfly's side, never a coordinate. A request to
// point, explain, or play one specified stone keeps its existing meaning.
public enum GomokuSide { Black, White }
public enum GomokuPhase { Wait, Reply, Won, Lost, Draw, Stopped }
public readonly record struct GomokuTurn(GomokuPhase Phase, BoardPoint? Move = null, bool Blocking = false);

public sealed partial class GomokuMatch(GomokuSide side)
{
    const int N = IntersectionGrid.Lines;
    const int Count = N*N;
    static readonly (int X,int Y)[] Axes = [(1,0), (0,1), (1,1), (1,-1)];
    public char Mine { get; } = side == GomokuSide.Black ? 'B' : 'W';
    public char Opponent => Mine == 'B' ? 'W' : 'B';
    public IntersectionGrid? Last { get; private set; }
    public BoardPoint? Pending { get; private set; }
    bool ended;

    [GeneratedRegex(@"\A(?:请(?:你)?|麻烦你)?(?:陪我|和我|跟我|我们(?:一起)?|我想(?:和你|跟你)|咱们)?(?:一起)?(?:来|玩|下|对弈)(?:一?[盘局把])?五子棋(?:吧)?(?:[，,。]?(?<role>我先(?:下|手)?|你先(?:下|手)?|[你我](?:执|下)[黑白](?:棋|子)?))?[。！!]?\z")]
    private static partial Regex Invite();

    public static GomokuSide? Invitation(string? text)
    {
        if (!DesktopCommand.Literal(text, 48)) return null;
        string phrase = text!.Trim();
        switch (phrase.ToLowerInvariant())
        {
            case "play gomoku": case "play gomoku as white": return GomokuSide.White;
            case "play gomoku as black": return GomokuSide.Black;
        }
        var request = Invite().Match(phrase.Replace(" ", ""));
        if (!request.Success) return null;
        var role = request.Groups["role"].Value;
        return role.StartsWith("你先", StringComparison.Ordinal) ||
            role.StartsWith('你') && role.Contains('黑') || role.StartsWith('我') && role.Contains('白')
            ? GomokuSide.Black : GomokuSide.White;
    }

    // The first observation can resume an existing local game. After that
    // only one opposing stone may wake the task. A dispatched reply must be
    // acknowledged separately. Neither a replay nor a reset grants a move.
    public GomokuTurn Observe(IntersectionGrid grid)
    {
        if (ended || grid.Size != N || grid.Cells.Length != Count) return End(GomokuPhase.Stopped);
        if (Last is { } prior)
        {
            if (grid == prior) return new(GomokuPhase.Wait);
            if (Pending != null || !OneStone(prior,grid,Opponent)) return End(GomokuPhase.Stopped);
        }
        int black=0, white=0;
        foreach (char cell in grid.Cells)
        {
            if (cell=='B') black++;
            else if (cell=='W') white++;
            else if (cell!='.') return End(GomokuPhase.Stopped);
        }
        if (black-white is < 0 or > 1) return End(GomokuPhase.Stopped);
        Last = grid;
        if (Winner(grid.Cells) is { } winner)
            return End(winner == Mine ? GomokuPhase.Won : GomokuPhase.Lost);
        if (black+white == Count) return End(GomokuPhase.Draw);
        if ((black==white ? 'B' : 'W') != Mine) return new(GomokuPhase.Wait);
        var turn = Choose(grid.Cells, Mine, Opponent);
        Pending = turn.Move;
        return turn;
    }

    public GomokuTurn Acknowledge(IntersectionGrid after)
    {
        if (ended || Last == null || Pending is not { } move || move.Expected(Last) != Mine ||
            !move.Verified(Last,after)) return End(GomokuPhase.Stopped);
        Last = after;
        Pending = null;
        if (Winner(after.Cells) == Mine) return End(GomokuPhase.Won);
        return after.Cells.Contains('.') ? new(GomokuPhase.Wait) : End(GomokuPhase.Draw);
    }

    GomokuTurn End(GomokuPhase phase)
    {
        ended = true;
        Pending = null;
        return new(phase);
    }

    static bool OneStone(IntersectionGrid before, IntersectionGrid after, char player)
    {
        if (before with { Cells=after.Cells } != after) return false;
        int changes = 0;
        for (int i = 0; i < Count; i++)
        {
            if (before.Cells[i] == after.Cells[i]) continue;
            if (++changes != 1 || before.Cells[i] != '.' || after.Cells[i] != player) return false;
        }
        return changes == 1;
    }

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
                if (side!=winner || new string(grid)!=before.Cells || Winner(before.Cells)!=null) return null;
                grid[cell.Index]=side;
                return Winner(new string(grid))==winner ? cell : null;
            }
            grid[cell.Index]=side;
        }
        return null;
    }


    static char At(string cells, int x, int y) => (uint)x < N && (uint)y < N ? cells[y*N+x] : '#';

    public static char? Winner(string cells)
    {
        if (cells.Length != Count) return null;
        for (int i=0; i<Count; i++)
        {
            var player = cells[i];
            if (player is not ('B' or 'W')) continue;
            foreach (var (dx,dy) in Axes)
            {
                int n=1;
                while (n<5 && At(cells,i%N+n*dx,i/N+n*dy)==player) n++;
                if (n==5) return player;
            }
        }
        return null;
    }

    // Score every five-cell segment through a candidate. This includes
    // broken fours and diagonal forks as well as contiguous runs. One win
    // outweighs any number of threats; an immediate block comes next.
    static int Score(string cells, int x, int y, char player)
    {
        int total = 0, threats = 0;
        foreach (var (dx,dy) in Axes)
        {
            int best=0, fours=0;
            for (int start=-4; start<=0; start++)
            {
                int stones=1;
                for (int k=start; k<start+5; k++)
                {
                    if (k==0) continue;
                    var cell = At(cells,x+k*dx,y+k*dy);
                    if (cell==player) stones++;
                    else if (cell!='.') { stones=0; break; }
                }
                if (stones==5) return 1_000_000;
                if (stones==4) fours++;
                best = Math.Max(best,stones);
                total += stones switch { 4=>1_200, 3=>90, 2=>8, _=>0 };
            }
            if (fours>=2) total+=25_000;
            if (best>=3) threats++;
        }
        return total + (threats>=2 ? 440 : 0);
    }

    static GomokuTurn Choose(string cells, char mine, char other)
    {
        int best = -1, value = int.MinValue;
        bool block = false;
        for (int i=0; i<Count; i++)
        {
            if (cells[i]!='.') continue;
            int x=i%N, y=i/N;
            int attack=Score(cells,x,y,mine), defend=Score(cells,x,y,other);
            int score=attack*12 + defend*10 - Math.Abs(x-N/2) - Math.Abs(y-N/2);
            if (score<=value) continue;
            best=i;
            value=score;
            block=defend==1_000_000 && attack!=1_000_000;
        }
        return new(GomokuPhase.Reply,new BoardPoint(best%N,best/N),block);
    }
}
