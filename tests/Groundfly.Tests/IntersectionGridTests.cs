using Groundfly.Core;

// Synthetic geometry only. These tests don't embed a game, a website, or
// any captured screen content. The last bytes of each row are padding.
static class IntersectionGridTests
{
    const int Width = 924, Height = 512, Stride = Width * 4 + 12;
    const int Wood = 0xDDB470, Ink = 0x74491B, Dark = 0x181818, Light = 0xF2F2F2;

    public static void Run(Action<bool, string> check)
    {
        var pixels = new byte[Height * Stride];
        void Paint(int x, int y, int w, int h, int rgb)
        {
            for (int j = y; j < y + h; j++)
                for (int i = x; i < x + w; i++)
                {
                    int offset = j * Stride + i * 4;
                    pixels[offset] = (byte)rgb;
                    pixels[offset + 1] = (byte)(rgb >> 8);
                    pixels[offset + 2] = (byte)(rgb >> 16);
                    pixels[offset + 3] = 255;
                }
        }
        void Grid(int left = 48, int top = 64, int step = 24, int count = 15)
        {
            int side = step * (count + 1), span = step * (count - 1);
            Paint(left - step, top - step, side, side, Wood);
            for (int i = 0; i < count; i++)
            {
                Paint(left + i * step - 1, top, 2, span, Ink);
                Paint(left, top + i * step - 1, span, 2, Ink);
            }
        }
        void Disk(int x, int y, int radius, int? rgb = null)
        {
            for (int j = -radius; j <= radius; j++)
                for (int i = -radius; i <= radius; i++)
                    if (i * i + j * j <= radius * radius)
                    {
                        if (rgb.HasValue) Paint(x + i, y + j, 1, 1, rgb.Value);
                        else
                        {
                            int offset = (y + j) * Stride + (x + i) * 4;
                            for (int k = offset; k < offset + 3; k++) pixels[k] = (byte)(pixels[k] * .72);
                        }
                    }
        }
        IntersectionGrid? Read() => IntersectionGrid.Detect(pixels, Width, Height, Stride);

        check(Read() == null && IntersectionGrid.Detect(pixels, Width, Height, Width * 4 - 1) == null &&
            IntersectionGrid.Detect(pixels.AsSpan(0, pixels.Length - 32), Width, Height, Stride) == null &&
            IntersectionGrid.Detect([], int.MaxValue, int.MaxValue, int.MaxValue) == null,
            "grid reader rejects invalid buffers and unrelated pixels");
        Grid();
        Disk(216, 232, 3, Ink);
        Disk(264, 256, 11);
        var empty = Read();
        check(empty is { Size: 15, Left: 48, Top: 64, Right: 384, Bottom: 400 } &&
            empty.Center(7, 7) == (216, 232) && empty.Cells == new string('.', 225),
            "line centers survive padding, star points and a translucent hover");
        bool invalid = false;
        try { empty!.Center(15, 0); }
        catch (ArgumentOutOfRangeException) { invalid = true; }
        check(invalid, "grid coordinates outside the detected range cannot produce screen points");

        Disk(216, 232, 11, Dark);
        Disk(240, 232, 11, Light);
        Disk(240, 232, 3, 0xFF0000);
        var pair = Read();
        check(pair != null && pair.Cells == new string('.', 112) + "BW" + new string('.', 111),
            "adjacent stones are classified independently of the last-move indicator");
        check(IntersectionGrid.Detect(pixels, Width, 406, Stride) == null &&
            IntersectionGrid.Detect(pixels.AsSpan(48 * Stride), Width, Height - 48, Stride) == null,
            "cropping even the frame of an otherwise readable grid fails closed");
        Grid(512, 72);
        check(Read() == null, "two visible grids are ambiguous");

        Array.Clear(pixels);
        Grid();
        Paint(48 + 3 * 24 - 1, 64, 2, 336, Wood);
        check(Read() == null, "one missing line invalidates the lattice");
        Grid();
        Paint(211, 228, 9, 9, Wood);
        check(Read() == null, "a missing crossing is not an empty intersection");
        Grid();
        Paint(204, 220, 24, 24, Dark);
        check(Read() == null, "a square occlusion is not a stone");
        Grid();
        Disk(216, 232, 11, 0x6D6D6D);
        check(Read() == null, "ambiguous opaque gray is not black");
        Grid();
        Disk(216, 232, 11, Light);
        check(Read() == null, "impossible alternating stone counts invalidate a reading");

        Array.Clear(pixels);
        Grid(342, 68, 18);
        Disk(342, 68, 8, Dark);
        Disk(594, 320, 8, Light);
        var corners = Read();
        check(corners != null && corners.Cells == "B" + new string('.', 223) + "W" &&
            corners.Center(0, 0) == (342, 68) && corners.Center(14, 14) == (594, 320),
            "scaled and translated grid includes both outermost intersections");
        Array.Clear(pixels);
        Grid();
        // Trim a square rim to 2/3 of a pitch. A rounded top row alone
        // underestimates its size. The four complete edges are still visible.
        Paint(24,40,384,8,0);
        Paint(24,416,384,8,0);
        Paint(24,48,8,368,0);
        Paint(400,48,8,368,0);
        Paint(32,48,3,2,0);
        Paint(397,48,3,2,0);
        Disk(216,232,10,Dark);
        Disk(216,232,3,0xAAAAAA);
        Disk(240,232,10,0xE6E1D5);
        Disk(240,232,3,0xD46A5A);
        var rounded=Read();
        check(rounded==pair,"rounded edges, shorter margins and tinted disks need no page-specific coordinates");
        Disk(240,232,10,0xE3D5A1);
        check(Read()==null,"a warm blank occlusion cannot be a white disk");
        Disk(240,232,10,0xE6E1D5);
        Paint(397,70,6,64,0);
        check(Read()==null,"rounded corner recovery still requires uninterrupted sides");

        Array.Clear(pixels);
        Grid(100, 80, 22, 13);
        check(Read() == null, "unsupported grid dimensions cannot masquerade as 15 by 15");
        bool cancelled = false;
        try { IntersectionGrid.Detect(pixels, Width, Height, Stride, new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        check(cancelled, "cancelled grid reads stop before scanning the frame");
    }
}
