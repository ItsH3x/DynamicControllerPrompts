using System.Reflection;
using Triforge.Api;

namespace TriforgeDynamicControls;

/// <summary>
/// Updates the in-game HUD extra item-slot labels (Triforge's ButtonItems overlay: L, R, X slots)
/// so they reflect the player's live keyboard or controller bindings (Xbox, PlayStation, Nintendo, Keyboard)
/// with native 1px black-outlined pixel glyphs and console-accurate face-button colors.
/// </summary>
public sealed class DynamicHudSlotLabels
{
    private const uint OutlineRgba = 0xFF181010u; // Exact dark outline used by ModImage.Text
    private const uint WhiteRgba   = 0xFFF8F8F8u;

    private static readonly string[] SlotTokens = { "L", "R", "SlotX" };

    private bool _bound;
    private ModImage[] _letters;
    private readonly string[] _lastBadge = new string[3];
    private readonly uint[] _lastColor = new uint[3];
    private bool _overridden;

    public void Update(DynamicControlResolver controls)
    {
        if (!EnsureBound())
            return;

        if (!controls.Enabled || controls.Style == PromptStyle.SnesClassic)
        {
            Reset();
            return;
        }

        bool useController = controls.IsUsingController;
        PromptStyle family = controls.ActiveControllerFamily;

        for (int i = 0; i < 3; i++)
        {
            string badge = DynamicStartButtons.ShortBadge(controls.ResolveToken(SlotTokens[i]));
            uint color = ResolveHudColor(badge, useController, family);

            if (_overridden && _letters[i] != null && _lastBadge[i] == badge && _lastColor[i] == color)
                continue;

            ModImage img = BuildGlyphImage(badge, color);
            if (img != null)
            {
                _letters[i] = img;
                _lastBadge[i] = badge;
                _lastColor[i] = color;
            }
        }

        _overridden = true;
    }

    public void Reset()
    {
        if (!_overridden)
            return;

        if (EnsureBound())
        {
            for (int i = 0; i < _letters.Length; i++)
                _letters[i] = null;
        }

        Array.Clear(_lastBadge);
        Array.Clear(_lastColor);
        _overridden = false;
    }

    internal static uint ResolveHudColor(string badge, bool useController, PromptStyle family)
    {
        if (!useController || string.IsNullOrEmpty(badge))
            return WhiteRgba;

        string b = badge.Trim().ToUpperInvariant();
        return family switch
        {
            PromptStyle.PlayStation => b switch
            {
                "△" => PackRgba(64, 224, 88),   // Green
                "○" => PackRgba(248, 72, 72),   // Red
                "✕" => PackRgba(88, 168, 248),  // Blue
                "□" => PackRgba(248, 112, 224), // Pink / Magenta
                _ => WhiteRgba
            },
            PromptStyle.Xbox => b switch
            {
                "Y" => PackRgba(248, 216, 48),  // Yellow
                "B" => PackRgba(248, 72, 72),   // Red
                "A" => PackRgba(64, 224, 88),   // Green
                "X" => PackRgba(88, 168, 248),  // Blue
                _ => WhiteRgba
            },
            PromptStyle.Nintendo => b switch
            {
                "X" => PackRgba(88, 168, 248),  // Blue
                "A" => PackRgba(248, 72, 72),   // Red
                "B" => PackRgba(248, 216, 48),  // Yellow
                "Y" => PackRgba(64, 224, 88),   // Green
                _ => WhiteRgba
            },
            _ => WhiteRgba
        };
    }

    private static uint PackRgba(byte r, byte g, byte b) =>
        0xFF000000u | ((uint)b << 16) | ((uint)g << 8) | r;

    internal static ModImage BuildGlyphImage(string badge, uint fillRgba)
    {
        if (string.IsNullOrEmpty(badge))
            return null;

        // Every HUD slot label MUST be strictly 10x10 (matching vanilla ModImage.Text("L"))
        // so Triforge's widescreen HudView keeps it anchored to the item-slot cluster.
        if (badge.Length == 1)
        {
            if (CustomGlyphs8x8.TryGetValue(badge[0], out var pattern))
                return RenderOutlined8x8(pattern, fillRgba);

            try
            {
                var img = ModImage.Text(badge, fillRgba, box: false);
                if (img != null && img.Width <= 10 && img.Height <= 10 && HasVisiblePixels(img))
                    return img;
            }
            catch { }

            return RenderOutlinedSingleMicro(badge[0], fillRgba);
        }

        return RenderOutlinedTwoChar(badge[0], badge[1], fillRgba);
    }

    private static bool HasVisiblePixels(ModImage img)
    {
        var px = img.GetPixels();
        if (px == null)
            return false;
        for (int i = 0; i < px.Length; i++)
        {
            if (px[i] != 0 && px[i] != OutlineRgba)
                return true;
        }
        return false;
    }

    private static ModImage RenderOutlinedSingleMicro(char c, uint fillRgba)
    {
        var mask = new bool[10, 10];
        char u = char.ToUpperInvariant(c);
        if (!DynamicStartButtons.FontMicro3x5.ContainsKey(u))
            u = '?';
        BlitMicro3x5(mask, u, startX: 3, startY: 2);
        return FinalizeOutlined10x10(mask, fillRgba);
    }

    private static ModImage RenderOutlinedTwoChar(char c0, char c1, uint fillRgba)
    {
        // Two 3x5 glyphs with 1px gap = 7x5 inner bitmap, centered at (1..7, 2..6),
        // leaving room for the full 1px dark outline inside 10x10 (0..8, 1..7).
        var mask = new bool[10, 10];
        char u0 = char.ToUpperInvariant(c0);
        char u1 = char.ToUpperInvariant(c1);
        if (!DynamicStartButtons.FontMicro3x5.ContainsKey(u0)) u0 = '?';
        if (!DynamicStartButtons.FontMicro3x5.ContainsKey(u1)) u1 = '?';
        BlitMicro3x5(mask, u0, startX: 1, startY: 2);
        BlitMicro3x5(mask, u1, startX: 5, startY: 2);
        return FinalizeOutlined10x10(mask, fillRgba);
    }

    private static void BlitMicro3x5(bool[,] mask, char c, int startX, int startY)
    {
        if (!DynamicStartButtons.FontMicro3x5.TryGetValue(c, out var glyph))
            return;

        int rows = Math.Min(5, glyph.Length);
        for (int r = 0; r < rows; r++)
        {
            string row = glyph[r];
            int cols = Math.Min(3, row.Length);
            for (int col = 0; col < cols; col++)
            {
                if (row[col] == '#')
                    mask[startY + r, startX + col] = true;
            }
        }
    }

    private static ModImage RenderOutlined8x8(string[] pattern, uint fillRgba)
    {
        var mask = new bool[10, 10];
        int rows = Math.Min(8, pattern.Length);
        int topPad = (10 - rows) / 2;

        for (int r = 0; r < rows; r++)
        {
            string row = pattern[r];
            int cols = Math.Min(8, row.Length);
            int leftPad = (10 - cols) / 2;
            for (int c = 0; c < cols; c++)
            {
                if (row[c] == '#')
                    mask[topPad + r, leftPad + c] = true;
            }
        }

        return FinalizeOutlined10x10(mask, fillRgba);
    }

    private static ModImage FinalizeOutlined10x10(bool[,] mask, uint fillRgba)
    {
        const int w = 10, h = 10;
        var pixels = new uint[w * h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (mask[y, x])
                {
                    pixels[y * w + x] = fillRgba;
                    continue;
                }

                bool touchesFill = false;
                for (int dy = -1; dy <= 1 && !touchesFill; dy++)
                {
                    int ny = y + dy;
                    if (ny < 0 || ny >= h) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx;
                        if (nx >= 0 && nx < w && mask[ny, nx])
                        {
                            touchesFill = true;
                            break;
                        }
                    }
                }

                if (touchesFill)
                    pixels[y * w + x] = OutlineRgba;
            }
        }

        return new ModImage(w, h, pixels, 0, 0);
    }

    private bool EnsureBound()
    {
        if (_bound)
            return _letters != null && _letters.Length >= 3;

        _bound = true;
        try
        {
            var biType = typeof(ModImage).Assembly.GetType("Triforge.Api.ButtonItems");
            var field = biType?.GetField("s_letters", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            _letters = field?.GetValue(null) as ModImage[];
        }
        catch
        {
            _letters = null;
        }

        return _letters != null && _letters.Length >= 3;
    }

    // Bold 2px-stroke 8x8 pixel bitmaps (wrapped with 1px dark outline -> 10x10)
    // matching native ModImage.Text stroke weight so icons stay crisp under xBRZ/CRT filters.
    internal static readonly Dictionary<char, string[]> CustomGlyphs8x8 = new()
    {
        // PlayStation face symbols (matching Start-menu 2px 1:1 geometry)
        ['✕'] = new[] {
            "##....##",
            ".##..##.",
            "..####..",
            "...##...",
            "...##...",
            "..####..",
            ".##..##.",
            "##....##"
        },
        ['○'] = new[] {
            "..####..",
            ".######.",
            "##....##",
            "##....##",
            "##....##",
            "##....##",
            ".######.",
            "..####.."
        },
        ['□'] = new[] {
            "########",
            "########",
            "##....##",
            "##....##",
            "##....##",
            "##....##",
            "########",
            "########"
        },
        ['△'] = new[] {
            "........",
            "...##...",
            "..####..",
            ".##..##.",
            ".##..##.",
            "##....##",
            "########",
            "########"
        },

        // Universal keyboard keycap glyphs (bold 2px strokes matching Start menu)
        ['⇧'] = new[] {
            "...##...",
            "..####..",
            ".######.",
            "########",
            "..####..",
            "..####..",
            "..####..",
            "..####.."
        },
        ['↵'] = new[] {
            "......##",
            "..##..##",
            ".###..##",
            "########",
            "########",
            ".###....",
            "..##....",
            "........"
        },
        ['⌫'] = new[] {
            "...#####",
            "..######",
            ".##...##",
            "##....##",
            "##....##",
            ".##...##",
            "..######",
            "...#####"
        },
        ['␣'] = new[] {
            "........",
            "........",
            "##....##",
            "##....##",
            "##....##",
            "########",
            "########",
            "........"
        },
        ['⇥'] = new[] {
            "......##",
            "..#...##",
            "..##..##",
            "#####.##",
            "#####.##",
            "..##..##",
            "..#...##",
            "......##"
        },
        ['↑'] = new[] {
            "...##...",
            "..####..",
            ".######.",
            "###..###",
            "...##...",
            "...##...",
            "...##...",
            "...##..."
        },
        ['↓'] = new[] {
            "...##...",
            "...##...",
            "...##...",
            "...##...",
            "###..###",
            ".######.",
            "..####..",
            "...##..."
        },
        ['←'] = new[] {
            "...##...",
            "..###...",
            ".####...",
            "########",
            "########",
            ".####...",
            "..###...",
            "...##..."
        },
        ['→'] = new[] {
            "...##...",
            "...###..",
            "...####.",
            "########",
            "########",
            "...####.",
            "...###..",
            "...##..."
        },

        // Punctuation/operator keys (bold 2px strokes matching GameFont weight)
        ['*'] = new[] {
            "........",
            "##....##",
            ".######.",
            "########",
            "########",
            ".######.",
            "##....##",
            "........"
        },
        ['/'] = new[] {
            "......##",
            ".....###",
            "....###.",
            "...###..",
            "..###...",
            ".###....",
            "###.....",
            "##......"
        },
        ['\\'] = new[] {
            "##......",
            "###.....",
            ".###....",
            "..###...",
            "...###..",
            "....###.",
            ".....###",
            "......##"
        },
        ['='] = new[] {
            "........",
            "########",
            "########",
            "........",
            "........",
            "########",
            "########",
            "........"
        },
        [';'] = new[] {
            "...##...",
            "...##...",
            "........",
            "........",
            "...##...",
            "...##...",
            "..##....",
            "........"
        },
        ['`'] = new[] {
            ".##.....",
            "..##....",
            "...##...",
            "........",
            "........",
            "........",
            "........",
            "........"
        },
        ['['] = new[] {
            ".######.",
            ".######.",
            ".##.....",
            ".##.....",
            ".##.....",
            ".##.....",
            ".######.",
            ".######."
        },
        [']'] = new[] {
            ".######.",
            ".######.",
            ".....##.",
            ".....##.",
            ".....##.",
            ".....##.",
            ".######.",
            ".######."
        },
        ['+'] = new[] {
            "........",
            "...##...",
            "...##...",
            ".######.",
            ".######.",
            "...##...",
            "...##...",
            "........"
        },
        ['-'] = new[] {
            "........",
            "........",
            "........",
            ".######.",
            ".######.",
            "........",
            "........",
            "........"
        },
        [','] = new[] {
            "........",
            "........",
            "........",
            "...###..",
            "...###..",
            "...###..",
            "..###...",
            ".##....."
        },
        ['.'] = new[] {
            "........",
            "........",
            "........",
            "........",
            "..####..",
            "..####..",
            "..####..",
            "........"
        },
        ['\''] = new[] {
            "...###..",
            "...###..",
            "...###..",
            "..###...",
            "..##....",
            "........",
            "........",
            "........"
        }
    };
}
