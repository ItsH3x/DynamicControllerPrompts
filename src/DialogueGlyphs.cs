using Triforge.Api;

namespace TriforgeDynamicControls;

/// <summary>
/// Registers missing 8x16 pixel-art control symbols (PlayStation ✕, ○, □, △ plus Nintendo '+'
/// and keyboard punctuation *, /, ;, =, \, `, :) directly into Triforge's native SNES dialogue
/// font so in-game text boxes never fall back to '?' and match the font's exact fill, outline,
/// and vertical baseline.
/// </summary>
internal static class DialogueGlyphs
{
    private static readonly Dictionary<char, (int Width, string[] Rows)> ControlPatterns = new()
    {
        ['✕'] = (8, new[]
        {
            "#.....#.",
            ".#...#..",
            "..#.#...",
            "...#....",
            "..#.#...",
            ".#...#..",
            "#.....#."
        }),
        ['○'] = (8, new[]
        {
            "..###...",
            ".#...#..",
            "#.....#.",
            "#.....#.",
            "#.....#.",
            ".#...#..",
            "..###..."
        }),
        ['□'] = (8, new[]
        {
            "#######.",
            "#.....#.",
            "#.....#.",
            "#.....#.",
            "#.....#.",
            "#.....#.",
            "#######."
        }),
        ['△'] = (8, new[]
        {
            "........",
            "...#....",
            "..#.#...",
            ".#...#..",
            ".#...#..",
            "#.....#.",
            "#######."
        }),
        ['+'] = (7, new[]
        {
            "........",
            "...#....",
            "...#....",
            ".#####..",
            "...#....",
            "...#....",
            "........"
        }),
        ['*'] = (7, new[]
        {
            "........",
            ".#.#.#..",
            "..###...",
            ".#####..",
            "..###...",
            ".#.#.#..",
            "........"
        }),
        ['/'] = (7, new[]
        {
            ".....#..",
            "....#...",
            "....#...",
            "...#....",
            "..#.....",
            "..#.....",
            ".#......"
        }),
        ['\\'] = (7, new[]
        {
            ".#......",
            "..#.....",
            "..#.....",
            "...#....",
            "....#...",
            "....#...",
            ".....#.."
        }),
        ['='] = (7, new[]
        {
            "........",
            "........",
            ".#####..",
            "........",
            ".#####..",
            "........",
            "........"
        }),
        [';'] = (5, new[]
        {
            "........",
            "..#.....",
            "..#.....",
            "........",
            "..#.....",
            "..#.....",
            ".#......"
        }),
        [':'] = (5, new[]
        {
            "........",
            "..#.....",
            "..#.....",
            "........",
            "..#.....",
            "..#.....",
            "........"
        }),
        ['`'] = (6, new[]
        {
            ".#......",
            "..#.....",
            "...#....",
            "........",
            "........",
            "........",
            "........"
        })
    };

    public static int RegisterControlSymbols()
    {
        var (fill, outline, capTop, capBottom) = InspectFontMetrics();
        int centerRow = (capTop + capBottom) / 2;
        int added = 0;

        foreach (var (ch, (width, rows)) in ControlPatterns)
        {
            if (Game.Graphics.Font.HasLetter(ch))
                continue;

            int topY = Math.Clamp(centerRow - rows.Length / 2, 1, 16 - rows.Length - 1);
            var pixels = BuildGlyph(rows, topY, fill, outline);
            Game.Graphics.Font.Add(ch, pixels, width: width);
            added++;
        }

        return added;
    }

    internal static byte[] BuildGlyph(string[] rows, int topY, byte fill, byte outline)
    {
        var raw = new byte[8 * 16];
        for (int r = 0; r < rows.Length; r++)
        {
            int y = topY + r;
            if (y < 0 || y >= 16)
                continue;

            string line = rows[r];
            for (int x = 0; x < 8 && x < line.Length; x++)
            {
                if (line[x] == '#')
                    raw[y * 8 + x] = fill;
            }
        }

        // Add a matching 1px outline around fill pixels (same technique as Triforge's SNES dialogue font).
        var outlined = (byte[])raw.Clone();
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                if (raw[y * 8 + x] != fill)
                    continue;

                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx >= 0 && nx < 8 && ny >= 0 && ny < 16 && outlined[ny * 8 + nx] == 0)
                            outlined[ny * 8 + nx] = outline;
                    }
                }
            }
        }

        return outlined;
    }

    private static (byte Fill, byte Outline, int CapTop, int CapBottom) InspectFontMetrics()
    {
        if (!Game.Graphics.Font.HasLetter('A'))
            return (2, 1, 4, 12);

        var px = Game.Graphics.Font.Letter('A');
        if (px == null || px.Length != 8 * 16)
            return (2, 1, 4, 12);

        var counts = new int[4];
        foreach (byte v in px)
            counts[v & 3]++;

        byte outline = 1;
        for (byte v = 2; v < 4; v++)
            if (counts[v] > counts[outline]) outline = v;

        byte fill = (byte)(outline == 1 ? 2 : 1);
        int best = -1;
        for (byte v = 1; v < 4; v++)
        {
            if (v != outline && counts[v] > best)
            {
                best = counts[v];
                fill = v;
            }
        }

        int minY = 16, maxY = -1;
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                if ((px[y * 8 + x] & 3) == fill)
                {
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        if (maxY < minY)
            return (fill, outline, 4, 12);

        return (fill, outline, minY, maxY);
    }
}
