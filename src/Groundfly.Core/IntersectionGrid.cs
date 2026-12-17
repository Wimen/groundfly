namespace Groundfly.Core;

// A snapshot of the visible intersections. All coordinates are pixels in
// the supplied image. This reader has no access to a browser or input device.
public sealed record IntersectionGrid(int Size, int Left, int Top, int Right, int Bottom, string Cells)
{
    internal const int Lines = 15;
    const int MinSide = 216;

    public (int X, int Y) Center(int column, int row)
    {
        if ((uint)column >= Size || Size < 2) throw new ArgumentOutOfRangeException(nameof(column));
        if ((uint)row >= Size) throw new ArgumentOutOfRangeException(nameof(row));
        int CenterOf(int a, int b, int index) => (int)Math.Round(a + (b - (double)a) * index / (Size - 1));
        return (CenterOf(Left, Right, column), CenterOf(Top, Bottom, row));
    }

    public static IntersectionGrid? Detect(ReadOnlySpan<byte> bgra, int width, int height, int stride,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (width is < MinSide or > 16384 || height is < MinSide or > 16384 ||
            stride < width * 4 || (long)stride * (height - 1) + width * 4 > bgra.Length) return null;
        return new Pixels(bgra, width, height, stride).Scan(ct);
    }

    readonly record struct Pixel(int R, int G, int B)
    {
        internal int Light => R + 2 * G + B;
        internal bool Wood => R >= 155 && G is > 95 and < 230 && B is > 30 and < 180 && R > G + 12 && G > B + 24;
        internal bool Warm => R > G + 8 && G > B + 15;
        internal bool Ink => R < 197 && G < 160 && B < 120 && Warm;
        internal bool Neutral => Math.Max(R, Math.Max(G, B)) - Math.Min(R, Math.Min(G, B)) <= 24;
        internal bool Red => R >= 180 && G < 125 && B < 120 && R - G > 80;
    }

    readonly ref struct Pixels(ReadOnlySpan<byte> source, int width, int height, int stride)
    {
        readonly ReadOnlySpan<byte> data = source;

        Pixel At(int x, int y)
        {
            var i = y * stride + 4 * x;
            return new(data[i + 2], data[i + 1], data[i]);
        }

        internal IntersectionGrid? Scan(CancellationToken ct)
        {
            IntersectionGrid? found = null;
            // A complete outer edge crosses at least two scan columns. Skip
            // solid fills and inspect only the transition into the wood.
            for (int y = 3; y + MinSide + 3 < height; y++)
            {
                if ((y & 31) == 0) ct.ThrowIfCancellationRequested();
                for (int x = MinSide / 2; x < width; x += MinSide / 2)
                {
                    if (!At(x, y).Wood || At(x, y - 1).Wood) continue;
                    int left = x, end = x + 1;
                    while (left > 0 && At(left - 1, y).Wood) left--;
                    while (end < width && At(end, y).Wood) end++;
                    x = end - 1;
                    int side = end - left;
                    if (side < MinSide || left < 3 || end + 3 >= width || y + side + 3 >= height) continue;
                    if (!Framed(left, y, side))
                    {
                        // A rounded corner shortens the very first wood row.
                        // Measure the width just inside the rim, then demand
                        // the same four independent edge checks as before.
                        int row = y + Math.Clamp(side / 95, 3, 10);
                        int start = left, limit = end;
                        while (start > 0 && At(start - 1, row).Wood) start--;
                        while (limit < width && At(limit, row).Wood) limit++;
                        if (start < 3 || limit + 3 >= width || limit - start == side ||
                            y + limit - start + 3 >= height || !Framed(start, y, limit - start)) continue;
                        left = start;
                        side = limit - start;
                    }
                    var candidate = Read(left, y, side, ct, out bool grid);
                    if (!grid) continue;
                    if (candidate == null || found != null) return null;
                    found = candidate;
                }
            }
            return found;
        }

        bool Framed(int x, int y, int side)
        {
            // Device scaling can antialias either end of the outer row.
            // Require visible inside AND outside pixels on all four sides.
            int step = Math.Max(1, side / 80);
            for (int i = 5; i < side - 5; i += step)
            {
                if (!At(x + i, y + 2).Wood || !At(x + i, y + side - 4).Wood ||
                    !At(x + 2, y + i).Wood || !At(x + side - 3, y + i).Wood ||
                    At(x + i, y - 3).Wood && At(x + i, y - 2).Wood ||
                    At(x + i, y + side + 2).Wood && At(x + i, y + side + 3).Wood ||
                    At(x - 3, y + i).Wood && At(x - 2, y + i).Wood ||
                    At(x + side + 2, y + i).Wood && At(x + side + 3, y + i).Wood) return false;
            }
            return true;
        }

        bool Line(int x, int y, int dx, int dy)
        {
            var center = At(x, y);
            return center.Ink && At(x - dx, y - dy).Light + At(x + dx, y + dy).Light - 2 * center.Light > 8 * 23;
        }

        // Project narrow dark ridges across most of the square. Checking
        // contrast on both sides distinguishes lines from the wood grain.
        bool Axis(int x, int y, int side, bool vertical, Span<double> lines, CancellationToken ct)
        {
            int gap = Math.Max(2, side / 125), step = Math.Max(1, side / 320);
            int count = 0, start = 0, weight = 0;
            double sum = 0;
            for (int i = side / 25; i < side - side / 25; i++)
            {
                if ((i & 31) == 0) ct.ThrowIfCancellationRequested();
                int score = 0, total = 0;
                for (int j = side / 9; j < side - side / 9; j += step)
                {
                    if (vertical ? Line(x + i, y + j, gap, 0) : Line(x + j, y + i, 0, gap)) score++;
                    total++;
                }
                if (score * 10 >= total * 3)
                {
                    if (weight == 0) start = i;
                    weight += score;
                    sum += (i + .5) * score;
                }
                else if (weight != 0)
                {
                    if (count == Lines || i - start > Math.Max(4, side / 70)) return false;
                    lines[count++] = sum / weight;
                    weight = 0;
                    sum = 0;
                }
            }
            if (count != Lines || weight != 0 || Math.Abs(lines[0] + lines[^1] - side) > 4) return false;
            double pitch = (lines[^1] - lines[0]) / (Lines - 1);
            double first = lines[0];
            if (pitch < 14 || lines[0] < pitch * .62 || lines[0] > pitch * 1.8) return false;
            for (int i = 0; i < Lines; i++)
            {
                if (Math.Abs(first + i * pitch - lines[i]) > 1.2) return false;
                lines[i] += vertical ? x : y;
            }
            return true;
        }

        IntersectionGrid? Read(int x, int y, int side, CancellationToken ct, out bool grid)
        {
            grid = false;
            Span<double> cols = stackalloc double[Lines], rows = stackalloc double[Lines];
            if (!Axis(x, y, side, true, cols, ct) || !Axis(x, y, side, false, rows, ct) ||
                Math.Abs((cols[^1] - cols[0]) - (rows[^1] - rows[0])) > 2) return null;
            grid = true;
            double pitch = (cols[^1] - cols[0]) / (Lines - 1);
            Span<char> cells = stackalloc char[Lines * Lines];
            int black = 0, white = 0;
            char last = '.';
            for (int j = 0; j < Lines; j++)
            {
                ct.ThrowIfCancellationRequested();
                for (int i = 0; i < Lines; i++)
                {
                    double cx = cols[i], cy = rows[j];
                    var stone = Stone(cx, cy, pitch);
                    if (stone == '?') return null;
                    cells[j * Lines + i] = stone;
                    if (stone == 'B') black++;
                    if (stone == 'W') white++;
                    if (At((int)cx, (int)cy).Red)
                    {
                        if (last != '.' || stone == '.') return null;
                        last = stone;
                    }
                    if (i + 1 < Lines && j + 1 < Lines && !At((int)((cx + cols[i + 1]) / 2),
                        (int)((cy + rows[j + 1]) / 2)).Wood) return null;
                    if (stone != '.') continue;
                    int index = j * Lines + i;
                    if (i > 0 && cells[index - 1] == '.' && !Arm(cx, cy, -pitch, 0, .5) ||
                        j > 0 && cells[index - Lines] == '.' && !Arm(cx, cy, 0, -pitch, .5)) return null;
                    // Every exposed arm must have a real line. In particular,
                    // a blank patch covering an intersection is not empty.
                    if (i > 0 && !Arm(cx, cy, -pitch, 0) || i + 1 < Lines && !Arm(cx, cy, pitch, 0) ||
                        j > 0 && !Arm(cx, cy, 0, -pitch) || j + 1 < Lines && !Arm(cx, cy, 0, pitch)) return null;
                }
            }
            if (black - white is < 0 or > 1 || last != '.' && last != (black == white ? 'W' : 'B')) return null;
            return new(Lines, (int)Math.Round(cols[0]), (int)Math.Round(rows[0]),
                (int)Math.Round(cols[^1]), (int)Math.Round(rows[^1]), new string(cells));
        }

        bool Arm(double x, double y, double dx, double dy, double fraction = .3)
        {
            int a = (int)(x + dx * fraction), b = (int)(y + dy * fraction);
            int gap = Math.Max(3, (int)(Math.Abs(dx + dy) * .15));
            for (int i = -2; i <= 2; i++)
                if (dx == 0 ? Line(a + i, b, gap, 0) : Line(a, b + i, 0, gap)) return true;
            return false;
        }

        char Stone(double x, double y, double pitch)
        {
            // Ignore the small last-move dot and the black star points.
            // A translucent hover keeps the warm hue AND the crossing lines.
            double inner = pitch * .21, outer = pitch * .35;
            int black = 0, white = 0, warm = 0, samples = 0, level = 0;
            int step = Math.Max(1, (int)(pitch / 32));
            for (int j = (int)(y - outer); j <= y + outer; j += step)
                for (int i = (int)(x - outer); i <= x + outer; i += step)
                {
                    double dx = i + .5 - x, dy = j + .5 - y, d2 = dx * dx + dy * dy;
                    if (d2 < inner * inner || d2 > outer * outer) continue;
                    var p = At(i, j);
                    if (p.Warm) warm++;
                    else if (p.Neutral && p.G < 172) black++;
                    else if (p.Neutral && p.G > 193) white++;
                    level += p.G;
                    samples++;
                }
            if (warm * 100 >= 98 * samples)
            {
                bool crossing = false;
                for (int j = (int)y - 1; j <= (int)y + 1; j++)
                    for (int i = (int)x - 1; i <= (int)x + 1; i++) crossing |= At(i, j).Ink;
                if (!crossing) return '?';
                int radius = (int)(pitch * .46);
                for (int j = (int)y - radius; j <= (int)y + radius; j += Math.Max(1, radius / 5))
                    for (int i = (int)x - radius; i <= (int)x + radius; i += Math.Max(1, radius / 5))
                        if (!At(i, j).Warm) return '?';
                return '.';
            }
            var value = black * 100 >= 98 * samples && level < 68 * samples ? 'B' :
                white * 100 >= 98 * samples && level > 218 * samples ? 'W' : '?';
            if (value == '?') return '?';
            var middle = At((int)x, (int)y);
            if (!middle.Red && (!middle.Neutral || (value == 'B' ? middle.G >= 194 : middle.G <= 202))) return '?';
            // A neutral square occlusion must not be mistaken for a disk.
            for (int sy = -1; sy <= 1; sy += 2)
                for (int sx = -1; sx <= 1; sx += 2)
                    if (!At((int)(x + sx * pitch * .4), (int)(y + sy * pitch * .4)).Warm) return '?';
            return value;
        }
    }
}
