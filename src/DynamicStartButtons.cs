using System.Reflection;
using Triforge.Api;

namespace TriforgeDynamicControls;

/// <summary>
/// Renders live 8x16 2bpp VRAM button icons in the classic SNES Start item menu (Y, X, L, R, and Action/A),
/// matching Nintendo's native bold 3px pillar aesthetic and passing through xBRZ/CRT filters cleanly.
///
/// Reserved VRAM button tiles (collision-free with Multi-Language Localization text tiles):
/// - Y (green): 0x0F0 / 0x0F1 (used directly by Hud_DrawYButtonItems -> 0-frame switch)
/// - X (blue):  0x00A / 0x00B (patched over 0x2CF0 / 0xACF0 in gRam + live BG3 VRAM tilemap)
/// - L (gray):  0x00E / 0x00F (used directly by Hud_DrawYButtonItems -> 0-frame switch)
/// - R (gray):  0x00C / 0x00D (used directly by Hud_DrawYButtonItems -> 0-frame switch)
/// - A (red):   0x008 / 0x009 (written to gRam[2, 22..23])
/// </summary>
public sealed class DynamicStartButtons
{
    private const int ActionBtnTop = 0x008, ActionBtnBot = 0x009;
    private const int ItemBtnTop   = 0x00A, ItemBtnBot   = 0x00B;

    // SNES BG3 palette slots on the Start menu:
    // 1 = Red, 2 = Yellow, 3 = Blue, 4 = Gray, 6 = Unused (reserved while menu is open for PS Pink/Magenta), 7 = Green.
    private const byte PalRed     = 1;
    private const byte PalYellow  = 2;
    private const byte PalBlue    = 3;
    private const byte PalGray    = 4;
    private const byte PalMagenta = 6;
    private const byte PalGreen   = 7;

    // PlayStation Square Pink/Magenta in SNES 15-bit BGR555: R=30, G=11, B=26 -> (26<<10)|(11<<5)|30 = 0x697E
    private const ushort PsMagentaBgr555 = 0x697E;
    private const ushort WhiteBgr555     = 0x7FFF;
    private const ushort BlackBgr555     = 0x0000;

    private const int StartMenuTilemapVram = 0x6800;

    private ushort[] _origF0, _origF1, _origF2;
    private readonly int[,] _grid = new int[16, 8];
    private bool _vramBound;

    private bool _pal6Overridden;
    private readonly ushort[] _savedPal6 = new ushort[4];

    private Func<byte> _getMainMod;
    private Func<byte> _getMapState;
    private Func<byte> _getSubMod;
    private Func<byte[]> _getGRam;
    private Action<byte> _setNmiSub;
    private Action<byte> _setUpdateCgram;
    private Func<ushort[]> _getVram;
    private Func<ushort[]> _getCgram;
    private Func<int, ushort> _getMainPal;
    private Action<int, ushort> _setMainPal;
    private byte[] _switchLrPalettes;
    private MethodInfo _getCurBtnIdxMethod;
    private MethodInfo _hudRebuildMethod;
    private MethodInfo _hudDrawAbilityBoxMethod;

    public void UpdateVram(DynamicControlResolver controls)
    {
        if (!EnsureVramBound())
            return;

        if (!controls.Enabled || controls.Style == PromptStyle.SnesClassic)
        {
            RestoreDynamicPalettes();
            return;
        }

        // Module 0x0E also runs the world, flute and dungeon maps; the item menu is its submodule 1.
        if (_getMainMod() != 0x0E || _getSubMod() != 1)
        {
            RestoreDynamicPalettes();
            return;
        }

        byte state = _getMapState();
        if (state is < 1 or > 12 || state == 5 || state == 6)
            return;

        var gRam = _getGRam();
        var vram = _getVram();
        if (gRam == null || vram == null || gRam.Length < 0x2000 || vram.Length < 0x7C00)
            return;

        if (_origF0 == null)
        {
            _origF0 = ReadMenu3OriginalTile(0x70);
            _origF1 = ReadMenu3OriginalTile(0x71);
            _origF2 = ReadMenu3OriginalTile(0x72);
        }

        int btnIdx = GetCurrentBtnIndex();

        string yBtn      = ShortBadge(controls.ResolveToken("Item"));
        string xBtn      = ShortBadge(controls.ResolveToken("SlotX"));
        string lBtn      = ShortBadge(controls.ResolveToken("L"));
        string rBtn      = ShortBadge(controls.ResolveToken("R"));
        string actionBtn = ShortBadge(controls.ResolveToken("Action"));

        bool useController = controls.IsUsingController;
        PromptStyle family = controls.ActiveControllerFamily;

        byte yPal      = ResolveButtonPalette(yBtn, useController, family, PalGreen);
        byte xPal      = ResolveButtonPalette(xBtn, useController, family, PalBlue);
        byte lPal      = ResolveButtonPalette(lBtn, useController, family, PalGray);
        byte rPal      = ResolveButtonPalette(rBtn, useController, family, PalGray);
        byte actionPal = ResolveButtonPalette(actionBtn, useController, family, PalRed);

        bool needsMagenta = yPal == PalMagenta || xPal == PalMagenta || lPal == PalMagenta || rPal == PalMagenta || actionPal == PalMagenta;
        if (needsMagenta)
            ApplyMagentaPalette();
        else
            RestoreMagentaPaletteOnly();

        if (_switchLrPalettes != null && _switchLrPalettes.Length >= 4)
        {
            _switchLrPalettes[0] = yPal;
            _switchLrPalettes[1] = xPal;
            _switchLrPalettes[2] = lPal;
            _switchLrPalettes[3] = rPal;
        }

        byte activeItemPal = btnIdx switch
        {
            0 => yPal,
            1 => xPal,
            2 => lPal,
            3 => rPal,
            _ => yPal
        };

        WriteAuthenticButton8x16(vram, ActionBtnTop, ActionBtnBot, actionBtn);
        ushort actTop = MakeBg3Tile(actionPal, ActionBtnTop);
        ushort actBot = MakeBg3Tile(actionPal, ActionBtnBot);
        WriteUvramTile(gRam, 2, 22, actTop);
        WriteUvramTile(gRam, 2, 23, actBot);
        PatchLiveTilePair(vram, 0x2C2, 0x2E2, 0x0F0, 0x0F2, ActionBtnTop, ActionBtnBot, actTop, actBot);

        WriteAuthenticButton8x16(vram, 0x0F0, 0x0F1, yBtn);
        WriteAuthenticButton8x16(vram, ItemBtnTop, ItemBtnBot, xBtn);
        WriteAuthenticButton8x16(vram, 0x00E, 0x00F, lBtn);
        WriteAuthenticButton8x16(vram, 0x00C, 0x00D, rBtn);

        if (btnIdx == 0)
        {
            ushort yTop = MakeBg3Tile(yPal, 0x0F0);
            ushort yBot = MakeBg3Tile(yPal, 0x0F1);
            WriteUvramTile(gRam, 2, 6, yTop);
            WriteUvramTile(gRam, 2, 7, yBot);
            PatchLiveTilePair(vram, 0x0C2, 0x0E2, 0x0F0, 0x0F1, 0x0F0, 0x0F1, yTop, yBot);
        }
        else if (btnIdx == 1)
        {
            ushort xTop = MakeBg3Tile(xPal, ItemBtnTop);
            ushort xBot = MakeBg3Tile(xPal, ItemBtnBot);
            WriteUvramTile(gRam, 2, 6, xTop);
            WriteUvramTile(gRam, 2, 7, xBot);
            PatchLiveTilePair(vram, 0x0C2, 0x0E2, 0x0F0, 0x0F0, ItemBtnTop, ItemBtnBot, xTop, xBot);
        }
        else if (btnIdx == 2)
        {
            ushort lTop = MakeBg3Tile(lPal, 0x00E);
            ushort lBot = MakeBg3Tile(lPal, 0x00F);
            WriteUvramTile(gRam, 2, 6, lTop);
            WriteUvramTile(gRam, 2, 7, lBot);
            PatchLiveTilePair(vram, 0x0C2, 0x0E2, 0x00E, 0x00F, 0x00E, 0x00F, lTop, lBot);
        }
        else if (btnIdx == 3)
        {
            ushort rTop = MakeBg3Tile(rPal, 0x00C);
            ushort rBot = MakeBg3Tile(rPal, 0x00D);
            WriteUvramTile(gRam, 2, 6, rTop);
            WriteUvramTile(gRam, 2, 7, rBot);
            PatchLiveTilePair(vram, 0x0C2, 0x0E2, 0x00C, 0x00D, 0x00C, 0x00D, rTop, rBot);
        }

        // Recolor Start-menu box borders live (ITEM, Selected Item, DO) in both gRam and live BG3 VRAM
        // without touching any interior item icons.
        RecolorBoxPerimeter(gRam, vram, 0, 5, 20, 19, activeItemPal);
        RecolorBoxPerimeter(gRam, vram, 21, 5, 30, 10, activeItemPal);
        RecolorBoxPerimeter(gRam, vram, 0, 21, 20, 29, actionPal);

        // Hud_DrawBottleMenu hardcodes Palette 7 (green) for the bottle selection ring;
        // recolor those ring tiles (0x061 / 0x070) to match the active item button palette.
        if (state is >= 7 and <= 11)
            RecolorBottleSelectionRing(gRam, vram, activeItemPal);

        _setNmiSub(1);
        gRam[0x116] = 0x22;
    }

    /// <summary>
    /// Restores button VRAM tiles and dynamic Start-menu palettes back to Nintendo's original ROM defaults
    /// and rebuilds the HUD tilemap if a game is loaded.
    /// </summary>
    public void Reset()
    {
        if (!EnsureVramBound())
            return;

        RestoreDynamicPalettes();

        var vram = _getVram();
        if (vram != null && vram.Length >= 0x7C00)
        {
            // Restore Menu2 button tiles (0x008..0x00F) and Menu3 button tiles (0x0F0..0x0F2)
            RestoreSheetRangeToVram(vram, SpriteSheetId.Menu2, 0x7000, 0x08, 0x0F);
            RestoreSheetRangeToVram(vram, SpriteSheetId.Menu3, 0x7400, 0x70, 0x72);
        }

        if (_hudRebuildMethod != null && _getMainMod() >= 6)
        {
            try { _hudRebuildMethod.Invoke(null, null); }
            catch { }
        }

        if (_getMainMod() == 0x0E && _getSubMod() == 1)
        {
            if (_hudDrawAbilityBoxMethod != null)
            {
                try { _hudDrawAbilityBoxMethod.Invoke(null, null); }
                catch { }
            }

            var gRam = _getGRam();
            if (gRam != null && gRam.Length > 0x116)
            {
                _setNmiSub(1);
                gRam[0x116] = 0x22;
            }
        }
    }

    internal static byte ResolveButtonPalette(string badge, bool useController, PromptStyle family, byte fallback)
    {
        if (!useController || string.IsNullOrEmpty(badge))
            return fallback;

        string b = badge.Trim().ToUpperInvariant();
        return family switch
        {
            PromptStyle.PlayStation => b switch
            {
                "△" => PalGreen,
                "○" => PalRed,
                "✕" => PalBlue,
                "□" => PalMagenta,
                _ => fallback
            },
            PromptStyle.Xbox => b switch
            {
                "Y" => PalYellow,
                "B" => PalRed,
                "A" => PalGreen,
                "X" => PalBlue,
                _ => fallback
            },
            PromptStyle.Nintendo => b switch
            {
                "X" => PalBlue,
                "A" => PalRed,
                "B" => PalYellow,
                "Y" => PalGreen,
                _ => fallback
            },
            _ => fallback
        };
    }

    private static ushort MakeBg3Tile(byte palette, int tileId) =>
        (ushort)(0x2000 | ((palette & 7) << 10) | (tileId & 0x3FF));

    private void ApplyMagentaPalette()
    {
        if (_getMainPal == null || _setMainPal == null)
            return;

        if (!_pal6Overridden)
        {
            for (int i = 0; i < 4; i++)
                _savedPal6[i] = _getMainPal(24 + i);
            _pal6Overridden = true;
        }

        WritePal6(BlackBgr555, PsMagentaBgr555, WhiteBgr555, BlackBgr555);
    }

    private void RestoreMagentaPaletteOnly()
    {
        if (!_pal6Overridden || _setMainPal == null)
            return;

        WritePal6(_savedPal6[0], _savedPal6[1], _savedPal6[2], _savedPal6[3]);
        _pal6Overridden = false;
    }

    private void RestoreDynamicPalettes()
    {
        RestoreMagentaPaletteOnly();

        if (_switchLrPalettes != null && _switchLrPalettes.Length >= 4)
        {
            _switchLrPalettes[0] = PalGreen;
            _switchLrPalettes[1] = PalBlue;
            _switchLrPalettes[2] = PalGray;
            _switchLrPalettes[3] = PalGray;
        }
    }

    private void WritePal6(ushort c0, ushort c1, ushort c2, ushort c3)
    {
        if (_getMainPal(24) != c0 || _getMainPal(25) != c1 || _getMainPal(26) != c2 || _getMainPal(27) != c3)
        {
            _setMainPal(24, c0);
            _setMainPal(25, c1);
            _setMainPal(26, c2);
            _setMainPal(27, c3);
            _setUpdateCgram?.Invoke(1);
        }

        var cgram = _getCgram?.Invoke();
        if (cgram != null && cgram.Length > 27)
        {
            cgram[24] = c0;
            cgram[25] = c1;
            cgram[26] = c2;
            cgram[27] = c3;
        }
    }

    private static void PatchLiveTilePair(
        ushort[] vram,
        int topOffset,
        int botOffset,
        int matchTopA,
        int matchBotA,
        int matchTopB,
        int matchBotB,
        ushort newTop,
        ushort newBot)
    {
        for (int baseAddr = 0x6000; baseAddr <= 0x6C00; baseAddr += 0x400)
        {
            int topId = vram[baseAddr + topOffset] & 0x3FF;
            int botId = vram[baseAddr + botOffset] & 0x3FF;
            if ((topId == matchTopA && botId == matchBotA) || (topId == matchTopB && botId == matchBotB))
            {
                vram[baseAddr + topOffset] = newTop;
                vram[baseAddr + botOffset] = newBot;
            }
        }
    }

    private static void RecolorBottleSelectionRing(byte[] gRam, ushort[] vram, byte palette)
    {
        for (int y = 12; y <= 28; y++)
        {
            for (int x = 23; x <= 28; x++)
            {
                int cell = x + y * 32;
                int offset = 0x1000 + cell * 2;
                ushort tile = (ushort)(gRam[offset] | (gRam[offset + 1] << 8));
                int tileId = tile & 0x3FF;
                if (tileId is 0x060 or 0x061 or 0x070)
                {
                    ushort updated = (ushort)((tile & ~0x1C00) | ((palette & 7) << 10));
                    if (updated != tile)
                    {
                        gRam[offset] = (byte)(updated & 0xFF);
                        gRam[offset + 1] = (byte)(updated >> 8);
                    }
                }

                int vramAddr = StartMenuTilemapVram + cell;
                ushort vTile = vram[vramAddr];
                int vTileId = vTile & 0x3FF;
                if (vTileId is 0x060 or 0x061 or 0x070)
                {
                    ushort vUpdated = (ushort)((vTile & ~0x1C00) | ((palette & 7) << 10));
                    if (vUpdated != vTile)
                        vram[vramAddr] = vUpdated;
                }
            }
        }
    }

    private static void RecolorBoxPerimeter(byte[] gRam, ushort[] vram, int x1, int y1, int x2, int y2, byte palette)
    {
        // Top row includes embedded border-header tiles (e.g. localized OBJETOS/ACCIONES whose trailing border line
        // uses color 1 while text uses color 2 = pure white in palettes 1, 2, 3, 6, 7).
        bool recolorTopHeaders = palette != PalGray;
        for (int x = x1; x <= x2; x++)
        {
            RecolorBorderTile(gRam, vram, x, y1, palette, includeEmbeddedHeaderTiles: recolorTopHeaders);
            RecolorBorderTile(gRam, vram, x, y2, palette, includeEmbeddedHeaderTiles: false);
        }

        // Left and right border columns (check both outer edge and +1/-1 inset for 1-tile box margins)
        int leftInner = x1 == 0 ? 1 : x1;
        int rightInner = x2 == 20 ? 19 : x2;
        for (int y = y1 + 1; y < y2; y++)
        {
            RecolorBorderTile(gRam, vram, x1, y, palette, includeEmbeddedHeaderTiles: false);
            if (leftInner != x1)
                RecolorBorderTile(gRam, vram, leftInner, y, palette, includeEmbeddedHeaderTiles: false);
            RecolorBorderTile(gRam, vram, x2, y, palette, includeEmbeddedHeaderTiles: false);
            if (rightInner != x2)
                RecolorBorderTile(gRam, vram, rightInner, y, palette, includeEmbeddedHeaderTiles: false);
        }
    }

    private static void RecolorBorderTile(byte[] gRam, ushort[] vram, int x, int y, byte palette, bool includeEmbeddedHeaderTiles)
    {
        if (x < 0 || x >= 32 || y < 0 || y >= 32)
            return;

        int cell = x + y * 32;
        int offset = 0x1000 + cell * 2;
        ushort tile = (ushort)(gRam[offset] | (gRam[offset + 1] << 8));
        int tileId = tile & 0x3FF;

        // Always recolor SNES box-border frame tiles (0x0F9 horiz, 0x0FB corner, 0x0FC vert);
        // on the top border row of non-gray palettes, also recolor embedded header tiles so their
        // trailing border line matches the box color while keeping header text crisp white (color 2).
        if (ShouldRecolorBorderTile(tileId, includeEmbeddedHeaderTiles))
        {
            ushort updated = (ushort)((tile & ~0x1C00) | ((palette & 7) << 10));
            if (updated != tile)
            {
                gRam[offset] = (byte)(updated & 0xFF);
                gRam[offset + 1] = (byte)(updated >> 8);
            }
        }

        int vramAddr = StartMenuTilemapVram + cell;
        ushort vTile = vram[vramAddr];
        int vTileId = vTile & 0x3FF;
        if (ShouldRecolorBorderTile(vTileId, includeEmbeddedHeaderTiles))
        {
            ushort vUpdated = (ushort)((vTile & ~0x1C00) | ((palette & 7) << 10));
            if (vUpdated != vTile)
                vram[vramAddr] = vUpdated;
        }
    }

    private static bool ShouldRecolorBorderTile(int tileId, bool includeEmbeddedHeaderTiles) =>
        tileId is 0x0F9 or 0x0FB or 0x0FC ||
        (includeEmbeddedHeaderTiles && tileId != 0x000 && tileId != 0x0F5);

    private void WriteAuthenticButton8x16(ushort[] vram, int tileTop, int tileBottom, string rawLabel)
    {
        string clean = Normalize(rawLabel);

        if (clean == "Y" && _origF0 != null && _origF1 != null)
        {
            RestoreVramTile(vram, _origF0, tileTop,    flipV: false);
            RestoreVramTile(vram, _origF1, tileBottom, flipV: false);
            return;
        }
        if (clean == "X" && _origF0 != null)
        {
            RestoreVramTile(vram, _origF0, tileTop,    flipV: false);
            RestoreVramTile(vram, _origF0, tileBottom, flipV: true);
            return;
        }
        if (clean == "A" && _origF0 != null && _origF2 != null)
        {
            RestoreVramTile(vram, _origF0, tileTop,    flipV: true);
            RestoreVramTile(vram, _origF2, tileBottom, flipV: false);
            return;
        }

        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 8; x++)
                _grid[y, x] = 3;

        if (clean.Length == 1)
        {
            if (PillarButton8x16.TryGetValue(clean[0], out var glyph16))
            {
                for (int y = 0; y < 16 && y < glyph16.Length; y++)
                {
                    string row = glyph16[y];
                    for (int x = 0; x < 8 && x < row.Length; x++)
                        if (row[x] == '#')
                            _grid[y, x] = 1;
                }
            }
            else
            {
                DrawTall3x14(_grid, clean[0], startX: 2);
            }
        }
        else if (clean.Length >= 2)
        {
            DrawTall3x14(_grid, clean[0], startX: 1);
            DrawTall3x14(_grid, clean[1], startX: 5);
        }

        Write2bppTile(vram, 0x7000 + tileTop * 8, _grid, rowOffset: 0);
        Write2bppTile(vram, 0x7000 + tileBottom * 8, _grid, rowOffset: 8);
    }

    private static ushort[] ReadMenu3OriginalTile(int localTile)
    {
        var sheet = Game.Graphics.SpriteSheets[SpriteSheetId.Menu3];
        if (sheet == null)
            return null;
        var px = sheet.OriginalIndexes;
        const int w = 128;
        int tx = (localTile & 0xF) * 8;
        int ty = (localTile >> 4) * 8;
        var tile = new ushort[8];
        for (int row = 0; row < 8; row++)
        {
            int lo = 0, hi = 0;
            for (int col = 0; col < 8; col++)
            {
                int val = px[(ty + row) * w + (tx + col)] & 3;
                int bit = 7 - col;
                lo |= (val & 1) << bit;
                hi |= ((val >> 1) & 1) << bit;
            }
            tile[row] = (ushort)(lo | (hi << 8));
        }
        return tile;
    }

    private static void RestoreSheetRangeToVram(ushort[] vram, SpriteSheetId sheetId, int vramBase, int firstLocalTile, int lastLocalTile)
    {
        var sheet = Game.Graphics.SpriteSheets[sheetId];
        if (sheet == null)
            return;
        var px = sheet.OriginalIndexes;
        const int w = 128;
        for (int local = firstLocalTile; local <= lastLocalTile; local++)
        {
            int tx = (local & 0xF) * 8;
            int ty = (local >> 4) * 8;
            int dst = vramBase + local * 8;
            for (int row = 0; row < 8; row++)
            {
                int lo = 0, hi = 0;
                for (int col = 0; col < 8; col++)
                {
                    int val = px[(ty + row) * w + (tx + col)] & 3;
                    int bit = 7 - col;
                    lo |= (val & 1) << bit;
                    hi |= ((val >> 1) & 1) << bit;
                }
                vram[dst + row] = (ushort)(lo | (hi << 8));
            }
        }
    }

    private static void RestoreVramTile(ushort[] vram, ushort[] src, int dstTile, bool flipV)
    {
        int dst = 0x7000 + dstTile * 8;
        for (int r = 0; r < 8; r++)
            vram[dst + r] = src[flipV ? 7 - r : r];
    }

    private static void Write2bppTile(ushort[] vram, int vramIndex, int[,] grid, int rowOffset)
    {
        for (int row = 0; row < 8; row++)
        {
            int lo = 0, hi = 0;
            for (int col = 0; col < 8; col++)
            {
                int val = grid[rowOffset + row, col];
                int bit = 7 - col;
                lo |= (val & 1) << bit;
                hi |= ((val >> 1) & 1) << bit;
            }
            vram[vramIndex + row] = (ushort)(lo | (hi << 8));
        }
    }

    private static void WriteUvramTile(byte[] gRam, int x, int y, ushort tile)
    {
        int offset = 0x1000 + (x + y * 32) * 2;
        gRam[offset] = (byte)(tile & 0xFF);
        gRam[offset + 1] = (byte)(tile >> 8);
    }

    private int GetCurrentBtnIndex()
    {
        if (_getCurBtnIdxMethod == null)
            return 0;
        try { return Convert.ToInt32(_getCurBtnIdxMethod.Invoke(null, null)); }
        catch { return 0; }
    }

    private bool EnsureVramBound()
    {
        if (_vramBound)
            return _getMainMod != null && _getGRam != null && _getVram != null;

        _vramBound = true;
        var gameAsm = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "Triforge.Game", StringComparison.OrdinalIgnoreCase));
        if (gameAsm == null) return false;

        const BindingFlags BF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var ramType = gameAsm.GetType("Triforge.ZeldaGame.Ram");
        var hudType = gameAsm.GetType("Triforge.ZeldaGame.Hud");
        var rtlType = gameAsm.GetType("Triforge.ZeldaGame.ZeldaRtl");
        if (ramType == null || rtlType == null) return false;

        _getMainMod     = MakeByteGetter(ramType, "main_module_index");
        _getMapState    = MakeByteGetter(ramType, "overworld_map_state");
        _getSubMod      = MakeByteGetter(ramType, "submodule_index");
        _setNmiSub      = MakeByteSetter(ramType, "nmi_subroutine_index");
        _setUpdateCgram = MakeByteSetter(ramType, "flag_update_cgram_in_nmi");

        var getMainPalMethod = ramType.GetMethod("Get_main_palette_buffer", BF, null, new[] { typeof(int) }, null);
        if (getMainPalMethod != null)
            _getMainPal = idx => Convert.ToUInt16(getMainPalMethod.Invoke(null, new object[] { idx }));

        var setMainPalMethod = ramType.GetMethod("Set_main_palette_buffer", BF, null, new[] { typeof(int), typeof(ushort) }, null);
        if (setMainPalMethod != null)
            _setMainPal = (idx, val) => setMainPalMethod.Invoke(null, new object[] { idx, val });

        var gRamField = rtlType.GetField("g_ram", BF);
        _getGRam = () => gRamField?.GetValue(null) as byte[];

        var envProp = rtlType.GetProperty("Env", BF);
        var envField = rtlType.GetField("Env", BF);
        _getVram = () =>
        {
            var env = envProp != null ? envProp.GetValue(null) : envField?.GetValue(null);
            if (env == null) return null;
            return env.GetType().GetField("vram", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(env) as ushort[];
        };
        _getCgram = () =>
        {
            var env = envProp != null ? envProp.GetValue(null) : envField?.GetValue(null);
            var ppu = env?.GetType().GetField("ppu", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(env);
            return ppu?.GetType().GetField("cgram", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(ppu) as ushort[];
        };

        _switchLrPalettes        = hudType?.GetField("kSwitchLR_palettes", BF)?.GetValue(null) as byte[];
        _getCurBtnIdxMethod      = hudType?.GetMethod("GetCurrentItemButtonIndex", BF);
        _hudRebuildMethod        = hudType?.GetMethod("Hud_Rebuild", BF, null, Type.EmptyTypes, null);
        _hudDrawAbilityBoxMethod = hudType?.GetMethod("Hud_DrawAbilityBox", BF, null, Type.EmptyTypes, null);
        return _getMainMod != null && _getGRam != null && _getVram != null;
    }

    private static Func<byte> MakeByteGetter(Type type, string name)
    {
        const BindingFlags BF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var f = type.GetField(name, BF);
        if (f != null) return () => Convert.ToByte(f.GetValue(null) ?? (byte)0);
        var p = type.GetProperty(name, BF);
        if (p != null) return () => Convert.ToByte(p.GetValue(null) ?? (byte)0);
        return () => 0;
    }

    private static Action<byte> MakeByteSetter(Type type, string name)
    {
        const BindingFlags BF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var f = type.GetField(name, BF);
        if (f != null) return v => f.SetValue(null, v);
        var p = type.GetProperty(name, BF);
        if (p != null) return v => p.SetValue(null, v);
        return _ => { };
    }

    internal static string ShortBadge(string resolved)
    {
        if (string.IsNullOrWhiteSpace(resolved)) return "?";
        string u = resolved.Trim().ToUpperInvariant();
        if (u.Contains("SHIFT") || u.Contains("MAYÚS") || u.Contains("MAYUS")) return "⇧";
        if (u.Contains("ENTER") || u.Contains("RETURN") || u.Contains("INTRO")) return "↵";
        if (u.Contains("BACKSPACE") || u.Contains("RETROCESO") || u == "BACK") return "⌫";
        if (u.Contains("SPACE") || u.Contains("ESPACIO") || u.Contains("ESPACE")) return "␣";
        if (u == "TAB" || u.Contains("TABUL")) return "⇥";
        if (u.Contains("CONTROL") || u.Contains("CTRL")) return "CT";
        if (u == "ALT" || u.EndsWith("ALT", StringComparison.Ordinal)) return "AL";
        if (u.Length == 2 && u[0] == 'D' && char.IsDigit(u[1])) return u[1].ToString();
        if (u.StartsWith("NUMPAD", StringComparison.Ordinal) && u.Length == 7 && char.IsDigit(u[6])) return u[6].ToString();
        if (u.StartsWith("NUM ", StringComparison.Ordinal) && u.Length == 5) return u[4].ToString();
        if (u.Length == 3 && u[0] == 'F' && char.IsDigit(u[1]) && char.IsDigit(u[2])) return u[1..];
        return u switch
        {
            "CRUZ" or "CROSS" => "✕",
            "CÍRCULO" or "CIRCULO" or "CIRCLE" => "○",
            "CUADRADO" or "SQUARE" => "□",
            "TRIÁNGULO" or "TRIANGULO" or "TRIANGLE" => "△",
            "UP" or "UP ARROW" or "ARRIBA" => "↑",
            "DOWN" or "DOWN ARROW" or "ABAJO" => "↓",
            "LEFT" or "LEFT ARROW" or "IZQUIERDA" => "←",
            "RIGHT" or "RIGHT ARROW" or "DERECHA" => "→",
            "CAPSLOCK" or "CAPS LOCK" => "CL",
            "NUMLOCK" or "NUM LOCK" => "NL",
            "SCROLL" or "SCROLLLOCK" or "SCROLL LOCK" => "SL",
            "PRINTSCREEN" or "PRINT SCREEN" or "PRTSC" => "PS",
            "DELETE" or "DEL" => "DL",
            "INSERT" or "INS" => "IN",
            "HOME" => "HM",
            "END" => "ED",
            "PAGEUP" or "PAGE UP" => "PU",
            "PAGEDOWN" or "PAGE DOWN" => "PD",
            "LEFTWINDOWS" or "RIGHTWINDOWS" or "LWIN" or "RWIN" or "WINDOWS" or "WIN" or "SUPER" => "WN",
            "LBRACKET" or "LEFTBRACKET" or "LEFT BRACKET" or "OEMOPENBRACKETS" or "OEM4" => "[",
            "RBRACKET" or "RIGHTBRACKET" or "RIGHT BRACKET" or "OEMCLOSEBRACKETS" or "OEM6" => "]",
            "OEMPLUS" or "ADD" => "+",
            "OEMMINUS" or "SUBTRACT" => "-",
            "MULTIPLY" => "*",
            "DIVIDE" or "OEM2" => "/",
            "DECIMAL" or "OEMPERIOD" => ".",
            "OEMCOMMA" => ",",
            "OEMSEMICOLON" or "OEM1" => ";",
            "OEMTILDE" or "OEM3" => "`",
            "OEMQUOTES" or "OEM7" => "'",
            "OEMBACKSLASH" or "OEMPIPE" or "OEM102" or "OEM5" => "\\",
            "OEMQUESTION" => "?",
            "OEM8" => "O8",
            var s when s.Length <= 2 => s,
            var s => s[..2]
        };
    }

    private static string Normalize(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.ToUpperInvariant();
    }

    private static void DrawTall3x14(int[,] grid, char c, int startX)
    {
        if (!FontMicro3x5.TryGetValue(c, out var g))
            return;
        int gw = Math.Min(3, g[0].Length);
        for (int gy = 0; gy < 5; gy++)
            for (int gx = 0; gx < gw; gx++)
                if (g[gy][gx] == '#')
                {
                    int y0 = 2 + (gy * 12) / 5;
                    int y1 = 2 + ((gy + 1) * 12) / 5;
                    for (int py = y0; py < y1 && py < 16; py++)
                        if (startX + gx < 8)
                            grid[py, startX + gx] = 1;
                }
    }

    internal static readonly Dictionary<char, string[]> FontMicro3x5 = new()
    {
        ['A'] = new[] { ".#.", "#.#", "###", "#.#", "#.#" },
        ['B'] = new[] { "##.", "#.#", "##.", "#.#", "##." },
        ['C'] = new[] { "###", "#..", "#..", "#..", "###" },
        ['D'] = new[] { "##.", "#.#", "#.#", "#.#", "##." },
        ['E'] = new[] { "###", "#..", "###", "#..", "###" },
        ['F'] = new[] { "###", "#..", "###", "#..", "#.." },
        ['G'] = new[] { ".##", "#..", "#.#", "#.#", ".##" },
        ['H'] = new[] { "#.#", "#.#", "###", "#.#", "#.#" },
        ['I'] = new[] { "###", ".#.", ".#.", ".#.", "###" },
        ['J'] = new[] { "..#", "..#", "..#", "#.#", ".#." },
        ['K'] = new[] { "#.#", "#.#", "##.", "#.#", "#.#" },
        ['L'] = new[] { "#..", "#..", "#..", "#..", "###" },
        ['M'] = new[] { "#.#", "###", "###", "#.#", "#.#" },
        ['N'] = new[] { "###", "#.#", "#.#", "#.#", "#.#" },
        ['O'] = new[] { ".#.", "#.#", "#.#", "#.#", ".#." },
        ['P'] = new[] { "##.", "#.#", "##.", "#..", "#.." },
        ['Q'] = new[] { ".#.", "#.#", "#.#", "##.", "..#" },
        ['R'] = new[] { "##.", "#.#", "##.", "#.#", "#.#" },
        ['S'] = new[] { "###", "#..", "###", "..#", "###" },
        ['T'] = new[] { "###", ".#.", ".#.", ".#.", ".#." },
        ['U'] = new[] { "#.#", "#.#", "#.#", "#.#", "###" },
        ['V'] = new[] { "#.#", "#.#", "#.#", "#.#", ".#." },
        ['W'] = new[] { "#.#", "#.#", "###", "###", "#.#" },
        ['X'] = new[] { "#.#", "#.#", ".#.", "#.#", "#.#" },
        ['Y'] = new[] { "#.#", "#.#", "###", ".#.", ".#." },
        ['Z'] = new[] { "###", "..#", ".#.", "#..", "###" },
        ['0'] = new[] { "###", "#.#", "#.#", "#.#", "###" },
        ['1'] = new[] { ".#.", "##.", ".#.", ".#.", "###" },
        ['2'] = new[] { "##.", "..#", ".#.", "#..", "###" },
        ['3'] = new[] { "##.", "..#", ".#.", "..#", "##." },
        ['4'] = new[] { "#.#", "#.#", "###", "..#", "..#" },
        ['5'] = new[] { "###", "#..", "###", "..#", "###" },
        ['6'] = new[] { "###", "#..", "###", "#.#", "###" },
        ['7'] = new[] { "###", "..#", "..#", "..#", "..#" },
        ['8'] = new[] { "###", "#.#", "###", "#.#", "###" },
        ['9'] = new[] { "###", "#.#", "###", "..#", "###" },
        ['+'] = new[] { "...", ".#.", "###", ".#.", "..." },
        ['-'] = new[] { "...", "...", "###", "...", "..." },
        ['?'] = new[] { "##.", "..#", ".#.", "...", ".#." },
    };

    internal static readonly Dictionary<char, string[]> PillarButton8x16 = new()
    {
        ['0'] = new[] {
            ".######.", "########", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "########", ".######."
        },
        ['1'] = new[] {
            "...###..", "..####..", ".#####..", "######..", "...###..", "...###..", "...###..", "...###..",
            "...###..", "...###..", "...###..", "...###..", "...###..", "########", "########", "########"
        },
        ['2'] = new[] {
            ".######.", "########", "###..###", ".....###", ".....###", "....####", "...####.", "..####..",
            ".####...", "####....", "###.....", "###.....", "###.....", "########", "########", "########"
        },
        ['3'] = new[] {
            ".######.", "########", "###..###", ".....###", ".....###", ".....###", "..#####.", "..#####.",
            "..#####.", ".....###", ".....###", ".....###", ".....###", "###..###", "########", ".######."
        },
        ['4'] = new[] {
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "########",
            "########", "########", ".....###", ".....###", ".....###", ".....###", ".....###", ".....###"
        },
        ['5'] = new[] {
            "########", "########", "########", "###.....", "###.....", "###.....", "#######.", "########",
            ".....###", ".....###", ".....###", ".....###", ".....###", "###..###", "########", ".######."
        },
        ['6'] = new[] {
            ".######.", "########", "###..###", "###.....", "###.....", "###.....", "#######.", "########",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "########", ".######."
        },
        ['7'] = new[] {
            "########", "########", "########", ".....###", ".....###", "....###.", "....###.", "...###..",
            "...###..", "..###...", "..###...", "..###...", "..###...", "..###...", "..###...", "..###..."
        },
        ['8'] = new[] {
            ".######.", "########", "###..###", "###..###", "###..###", "###..###", ".######.", ".######.",
            ".######.", "###..###", "###..###", "###..###", "###..###", "###..###", "########", ".######."
        },
        ['9'] = new[] {
            ".######.", "########", "###..###", "###..###", "###..###", "###..###", "###..###", "########",
            ".#######", ".....###", ".....###", ".....###", ".....###", "###..###", "########", ".######."
        },
        ['+'] = new[] {
            "........", "........", "...##...", "...##...", "...##...", "...##...", "########", "########",
            "########", "...##...", "...##...", "...##...", "...##...", "........", "........", "........"
        },
        ['-'] = new[] {
            "........", "........", "........", "........", "........", "........", "########", "########",
            "########", "........", "........", "........", "........", "........", "........", "........"
        },
        ['?'] = new[] {
            ".######.", "########", "###..###", ".....###", ".....###", "....###.", "...###..", "...###..",
            "...###..", "...###..", "........", "........", "...###..", "...###..", "...###..", "........"
        },
        ['*'] = new[] {
            "........", "........", "........", "###..###", ".######.", "########", "########", ".######.",
            "###..###", "........", "........", "........", "........", "........", "........", "........"
        },
        ['/'] = new[] {
            "......##", ".....###", ".....###", "....###.", "....###.", "...###..", "...###..", "..###...",
            "..###...", ".###....", ".###....", "###.....", "###.....", "##......", "........", "........"
        },
        ['\\'] = new[] {
            "##......", "###.....", "###.....", ".###....", ".###....", "..###...", "..###...", "...###..",
            "...###..", "....###.", "....###.", ".....###", ".....###", "......##", "........", "........"
        },
        ['='] = new[] {
            "........", "........", "........", "........", "########", "########", "########", "........",
            "........", "########", "########", "########", "........", "........", "........", "........"
        },
        [';'] = new[] {
            "........", "........", "...###..", "...###..", "...###..", "........", "........", "........",
            "...###..", "...###..", "...###..", "..###...", ".###....", "........", "........", "........"
        },
        [','] = new[] {
            "........", "........", "........", "........", "........", "........", "........", "........",
            "...###..", "...###..", "...###..", "..###...", ".###....", "........", "........", "........"
        },
        ['.'] = new[] {
            "........", "........", "........", "........", "........", "........", "........", "........",
            "........", "........", "........", "..####..", "..####..", "..####..", "..####..", "........"
        },
        ['\''] = new[] {
            "...###..", "...###..", "...###..", "..###...", "..###...", "........", "........", "........",
            "........", "........", "........", "........", "........", "........", "........", "........"
        },
        ['`'] = new[] {
            ".###....", "..###...", "...###..", "....###.", "........", "........", "........", "........",
            "........", "........", "........", "........", "........", "........", "........", "........"
        },
        ['['] = new[] {
            ".######.", ".######.", ".######.", ".###....", ".###....", ".###....", ".###....", ".###....",
            ".###....", ".###....", ".###....", ".###....", ".###....", ".######.", ".######.", ".######."
        },
        [']'] = new[] {
            ".######.", ".######.", ".######.", "....###.", "....###.", "....###.", "....###.", "....###.",
            "....###.", "....###.", "....###.", "....###.", "....###.", ".######.", ".######.", ".######."
        },
        ['B'] = new[] {
            "######..", "#######.", "###..###", "###..###", "###..###", "###..###", "#######.", "#######.",
            "#######.", "###..###", "###..###", "###..###", "###..###", "###..###", "#######.", "######.."
        },
        ['C'] = new[] {
            ".######.", "########", "###..###", "###.....", "###.....", "###.....", "###.....", "###.....",
            "###.....", "###.....", "###.....", "###.....", "###.....", "###..###", "########", ".######."
        },
        ['D'] = new[] {
            "######..", "#######.", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "#######.", "######.."
        },
        ['E'] = new[] {
            "########", "########", "########", "###.....", "###.....", "###.....", "#######.", "#######.",
            "#######.", "###.....", "###.....", "###.....", "###.....", "########", "########", "########"
        },
        ['F'] = new[] {
            "########", "########", "########", "###.....", "###.....", "###.....", "#######.", "#######.",
            "#######.", "###.....", "###.....", "###.....", "###.....", "###.....", "###.....", "###....."
        },
        ['G'] = new[] {
            ".######.", "########", "###..###", "###.....", "###.....", "###.....", "###.####", "###.####",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "########", ".######."
        },
        ['H'] = new[] {
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "########", "########",
            "########", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###"
        },
        ['I'] = new[] {
            "########", "########", "..####..", "..####..", "..####..", "..####..", "..####..", "..####..",
            "..####..", "..####..", "..####..", "..####..", "..####..", "..####..", "########", "########"
        },
        ['J'] = new[] {
            ".....###", ".....###", ".....###", ".....###", ".....###", ".....###", ".....###", ".....###",
            ".....###", ".....###", "###..###", "###..###", "###..###", "###..###", "########", ".######."
        },
        ['K'] = new[] {
            "###..###", "###..###", "###..###", "###.###.", "######..", "#####...", "####....", "#####...",
            "######..", "###.###.", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###"
        },
        ['L'] = new[] {
            "###.....", "###.....", "###.....", "###.....", "###.....", "###.....", "###.....", "###.....",
            "###.....", "###.....", "###.....", "###.....", "###.....", "########", "########", "########"
        },
        ['M'] = new[] {
            "###..###", "########", "########", "########", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###"
        },
        ['N'] = new[] {
            "###..###", "####.###", "####.###", "########", "########", "########", "###.####", "###.####",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###"
        },
        ['O'] = new[] {
            ".######.", "########", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "########", ".######."
        },
        ['P'] = new[] {
            "######..", "#######.", "###..###", "###..###", "###..###", "###..###", "#######.", "######..",
            "###.....", "###.....", "###.....", "###.....", "###.....", "###.....", "###.....", "###....."
        },
        ['Q'] = new[] {
            ".######.", "########", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", "###.####", "###.####", "########", ".#######", ".....###"
        },
        ['R'] = new[] {
            "######..", "#######.", "###..###", "###..###", "###..###", "###..###", "#######.", "######..",
            "###.###.", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###"
        },
        ['S'] = new[] {
            ".######.", "########", "###..###", "###.....", "###.....", "#####...", ".######.", "..######",
            "...#####", ".....###", ".....###", ".....###", ".....###", "###..###", "########", ".######."
        },
        ['T'] = new[] {
            "########", "########", "########", "..####..", "..####..", "..####..", "..####..", "..####..",
            "..####..", "..####..", "..####..", "..####..", "..####..", "..####..", "..####..", "..####.."
        },
        ['U'] = new[] {
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "########", ".######."
        },
        ['V'] = new[] {
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", ".######.", ".######.", "..####..", "..####..", "...##..."
        },
        ['W'] = new[] {
            "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###", "###..###",
            "###..###", "###..###", "###..###", "###..###", "########", "########", "########", "###..###"
        },
        ['Z'] = new[] {
            "########", "########", "########", ".....###", "....####", "....###.", "...####.", "...###..",
            "..####..", "..###...", ".####...", ".###....", "###.....", "########", "########", "########"
        },
        ['□'] = new[] {
            "........", "........", "........", "........",
            "########", "########", "##....##", "##....##",
            "##....##", "##....##", "########", "########",
            "........", "........", "........", "........"
        },
        ['○'] = new[] {
            "........", "........", "........", "........",
            "..####..", ".######.", "##....##", "##....##",
            "##....##", "##....##", ".######.", "..####..",
            "........", "........", "........", "........"
        },
        ['△'] = new[] {
            "........", "........", "........", "........",
            "........", "...##...", "..####..", ".##..##.",
            ".##..##.", "##....##", "########", "########",
            "........", "........", "........", "........"
        },
        ['✕'] = new[] {
            "........", "........", "........", "........",
            "##....##", ".##..##.", "..####..", "...##...",
            "...##...", "..####..", ".##..##.", "##....##",
            "........", "........", "........", "........"
        },
        ['↵'] = new[] {
            "........", "......##", "......##", "......##", "......##", "..##..##", ".###..##", "########",
            "########", ".###....", "..##....", "........", "........", "........", "........", "........"
        },
        ['␣'] = new[] {
            "........", "........", "........", "........", "........", "........", "........", "........",
            "##....##", "##....##", "##....##", "##....##", "########", "########", "........", "........"
        },
        ['⇧'] = new[] {
            "........", "...##...", "..####..", ".######.", "########", "########", "..####..", "..####..",
            "..####..", "..####..", "..####..", "..####..", "..####..", "..####..", "........", "........"
        },
        ['⇥'] = new[] {
            "........", "........", "......##", "..##..##", "..###.##", "########", "########", "..###.##",
            "..##..##", "......##", "........", "........", "........", "........", "........", "........"
        },
        ['⌫'] = new[] {
            "........", "........", "........", "...#####", "..######", ".###..##", "###.##.#", "##..##.#",
            "###.##.#", ".###..##", "..######", "...#####", "........", "........", "........", "........"
        },
        ['↑'] = new[] {
            "........", "...##...", "..####..", ".######.", "########", "..####..", "..####..", "..####..",
            "..####..", "..####..", "..####..", "..####..", "..####..", "..####..", "........", "........"
        },
        ['↓'] = new[] {
            "........", "..####..", "..####..", "..####..", "..####..", "..####..", "..####..", "..####..",
            "..####..", "..####..", "########", ".######.", "..####..", "...##...", "........", "........"
        },
        ['←'] = new[] {
            "........", "........", "........", "...##...", "..###...", ".####...", "########", "########",
            ".####...", "..###...", "...##...", "........", "........", "........", "........", "........"
        },
        ['→'] = new[] {
            "........", "........", "........", "...##...", "...###..", "...####.", "########", "########",
            "...####.", "...###..", "...##...", "........", "........", "........", "........", "........"
        },
    };
}
