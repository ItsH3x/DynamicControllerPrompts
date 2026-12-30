using System.Text.RegularExpressions;
using Triforge.Api;

namespace TriforgeDynamicControls;

public enum PromptStyle
{
    Auto = 0,
    Xbox = 1,
    PlayStation = 2,
    Nintendo = 3,
    Keyboard = 4,
    SnesClassic = 5
}

/// <summary>
/// Abstraction over live control bindings so the resolver can be verified deterministically
/// without requiring an active Triforge runtime instance.
/// </summary>
internal interface IControlBindingsSource
{
    bool HasConnectedController { get; }
    IReadOnlyList<string> ConnectedControllers { get; }
    bool IsItemEquippedOnX { get; }
    string GetKeyboardName(Buttons button);
    (string Name, string ControllerName)? GetControllerBinding(Buttons button);
    IReadOnlyList<(string Name, string ControllerName)> GetMenuBindings(bool controller);
    bool AnyHeld(bool keyboard);
}

internal sealed class LiveControlBindingsSource : IControlBindingsSource
{
    private static bool _xItemProbeInitialized;
    private static System.Reflection.FieldInfo _features0Field;
    private static int _switchLrMask;
    private static System.Reflection.MethodInfo _itemOnButtonMethod;

    public IReadOnlyList<string> ConnectedControllers =>
        Game.Controls.ConnectedControllers() ?? (IReadOnlyList<string>)Array.Empty<string>();

    public bool HasConnectedController => ConnectedControllers.Count > 0;

    public bool IsItemEquippedOnX => ProbeItemEquippedOnX();

    public string GetKeyboardName(Buttons button) =>
        Game.Controls.Keyboard(button)?.Name;

    public (string Name, string ControllerName)? GetControllerBinding(Buttons button)
    {
        var input = Game.Controls.Controller(button);
        return input == null ? null : (input.Name, input.ControllerName);
    }

    public IReadOnlyList<(string Name, string ControllerName)> GetMenuBindings(bool controller)
    {
        var inputs = controller ? Game.Controls.MenuController : Game.Controls.MenuKeyboard;
        if (inputs == null || inputs.Count == 0)
            return Array.Empty<(string, string)>();

        var result = new List<(string, string)>(inputs.Count);
        foreach (var i in inputs)
            result.Add((i.Name, i.ControllerName));
        return result;
    }

    public bool AnyHeld(bool keyboard)
    {
        var held = Game.Controls.HeldInputs(keyboard: keyboard);
        return held != null && held.Count > 0;
    }

    private static bool ProbeItemEquippedOnX()
    {
        try
        {
            if (!_xItemProbeInitialized)
            {
                _xItemProbeInitialized = true;
                var gameAsm = AppDomain.CurrentDomain.GetAssemblies()
                    .FirstOrDefault(a => string.Equals(a.GetName().Name, "Triforge.Game", StringComparison.OrdinalIgnoreCase));
                if (gameAsm != null)
                {
                    var featuresType = gameAsm.GetType("Triforge.ZeldaGame.Features");
                    _features0Field = featuresType?.GetField("enhanced_features0", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    var maskField = featuresType?.GetField("kFeatures0_SwitchLR", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                    if (maskField != null)
                        _switchLrMask = Convert.ToInt32(maskField.GetValue(null));

                    var hudType = gameAsm.GetType("Triforge.ZeldaGame.Hud");
                    _itemOnButtonMethod = hudType?.GetMethod("ItemOnButton", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null, new[] { typeof(int) }, null);
                }
            }

            if (_features0Field == null || _itemOnButtonMethod == null || _switchLrMask == 0)
                return false;

            int features0 = Convert.ToInt32(_features0Field.GetValue(null));
            if ((features0 & _switchLrMask) == 0)
                return false;

            int itemOnX = Convert.ToInt32(_itemOnButtonMethod.Invoke(null, new object[] { 1 }));
            return itemOnX != 0;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Resolves semantic control placeholders ({btn:Map}, {btn:Sword}, {btn:Action}, {btn:Item}, {btn:Dpad}, etc.)
/// AND unmodified SNES ROM control prompts ([A], [B], [X], [Y], Start/Select Button, Control Pad)
/// against the player's live Game.Controls bindings and active input device.
/// </summary>
public sealed class DynamicControlResolver
{
    private static readonly Regex TokenRegex = new(@"\{btn:([A-Za-z0-9_]+)\}", RegexOptions.Compiled);

    // Matches unmodified ROM face-button tags ([A], [B], [X], [Y], [L], [R]) and optional following "Button"
    // even across SNES line-break tags like [A][3]Button.
    private static readonly Regex VanillaTagButtonRegex = new(
        @"\[(A|B|X|Y|L|R)\](?:((?:\s|\[(?:2|3|Scroll|Waitkey)\])+)([Bb]utton|BUTTON)\b)?",
        RegexOptions.Compiled);

    // Matches "Start Button" / "Select Button" in unmodified ROM dialogues (preserving inline line-break tags).
    private static readonly Regex VanillaNamedButtonRegex = new(
        @"\b(Start|Select)((?:\s|\[(?:2|3|Scroll|Waitkey)\])+)([Bb]utton|BUTTON)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Matches "<Direction> on the ... Control Pad" across optional inline line-break tags.
    private static readonly Regex VanillaDirOnPadRegex = new(
        @"\b(Up|Down|Left|Right)(\s+on\s+the(?:\s|\[(?:2|3|Scroll|Waitkey)\])+)Control((?:\s|\[(?:2|3|Scroll|Waitkey)\])+)Pad\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Matches standalone "Control Pad" across optional inline line-break tags.
    private static readonly Regex VanillaControlPadRegex = new(
        @"\bControl((?:\s|\[(?:2|3|Scroll|Waitkey)\])+)Pad\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex PageBreakRegex = new(@"(\[Waitkey\]\[Scroll\]|\[Waitkey\])", RegexOptions.Compiled);
    private static readonly Regex LineBreakTagRegex = new(@"\[(?:1|2|3|Scroll)\]", RegexOptions.Compiled);
    private static readonly Regex InlineTagRegex = new(@"\[[^\]]+\]", RegexOptions.Compiled);
    private static readonly Regex LeadingControlTagsRegex = new(
        @"^(?:\[(?:Window \d+|Speed \d+|Position \d+|Color \d+|ScrollSpd \d+|Wait \d+|Sound \d+)\])+",
        RegexOptions.Compiled);
    private static readonly Regex TrailingControlTagsRegex = new(
        @"(?:\[(?:Item|Choose\d?|Sound \d+|NextPic|Selchg)\])+$",
        RegexOptions.Compiled);
    private static readonly Regex ZeroWidthTagRegex = new(
        @"^\[(?:Waitkey|Item|Choose\d?|Window \d+|Speed \d+|Position \d+|Color \d+|Sound \d+|Wait \d+|ScrollSpd \d+|NextPic|Selchg|Number \d+)\]$",
        RegexOptions.Compiled);

    private const int SafeLineMaxChars = 30;
    private const int ReflowTargetChars = 29;

    private readonly IControlBindingsSource _source;
    private bool _lastUsedController;

    public DynamicControlResolver()
        : this(new LiveControlBindingsSource())
    {
    }

    internal DynamicControlResolver(IControlBindingsSource source, bool lastUsedController = false)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _lastUsedController = lastUsedController;
    }

    public bool Enabled { get; set; } = true;
    public bool ReplaceVanillaPrompts { get; set; } = true;
    public PromptStyle Style { get; set; } = PromptStyle.Auto;

    internal bool IsUsingController => Enabled && Style != PromptStyle.SnesClassic && ShouldUseController();
    internal PromptStyle ActiveControllerFamily => ResolveControllerFamily();

    public void UpdateActiveDevice()
    {
        if (_source.AnyHeld(keyboard: false))
        {
            _lastUsedController = true;
            return;
        }

        if (_source.AnyHeld(keyboard: true))
        {
            _lastUsedController = false;
        }
    }

    public string Resolve(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        // 1. Explicit {btn:...} tokens (e.g. Multi-Language Localization / MultiLanguageLocalization or custom mods) take priority
        //    and skip the vanilla ROM pass to guarantee zero double-substitution.
        if (text.Contains("{btn:", StringComparison.Ordinal))
            return TokenRegex.Replace(text, match => ResolveToken(match.Groups[1].Value));

        // 2. Unmodified ROM dialogues (any ROM language for [A]/[B]/[X]/[Y], plus English Start/Select Button and Control Pad)
        if (!Enabled || !ReplaceVanillaPrompts || Style == PromptStyle.SnesClassic)
            return text;

        return ResolveVanillaPrompts(text);
    }

    public string ResolveToken(string token)
    {
        if (IsDirectionalPadToken(token))
        {
            bool spanish = string.Equals(token, "cruceta", StringComparison.OrdinalIgnoreCase);
            if (!Enabled || Style == PromptStyle.SnesClassic)
                return spanish ? "Cruceta" : "Control Pad";

            return FormatDirectionalPad(ShouldUseController(), sep: " ", spanish: spanish);
        }

        if (!TryMapSemanticToken(token, out var snesButton, out var isPauseMenu))
            return token;

        if (!Enabled || Style == PromptStyle.SnesClassic)
            return FormatSnesClassic(snesButton, isPauseMenu);

        return ResolveButtonLabel(snesButton, isPauseMenu, out _);
    }

    private string ResolveVanillaPrompts(string text)
    {
        bool hasBracket = text.Contains('[', StringComparison.Ordinal);
        bool hasButtonWord = text.Contains("Button", StringComparison.OrdinalIgnoreCase);
        bool hasControlPad = text.Contains("Control", StringComparison.OrdinalIgnoreCase) &&
                             text.Contains("Pad", StringComparison.OrdinalIgnoreCase);

        if (!hasBracket && !hasButtonWord && !hasControlPad)
            return text;

        string result = text;

        if (hasBracket)
        {
            result = VanillaTagButtonRegex.Replace(result, match =>
            {
                string tag = match.Groups[1].Value;
                string semantic = tag switch
                {
                    "A" => "Action",
                    "B" => "Sword",
                    "X" => "Map",
                    "Y" => "Item",
                    "L" => "L",
                    "R" => "R",
                    _ => tag
                };

                if (!TryMapSemanticToken(semantic, out var snesButton, out _))
                    return match.Value;

                string label = ResolveButtonLabel(snesButton, isPauseMenu: false, out bool usedController);
                if (!match.Groups[3].Success)
                    return label;

                string sep = match.Groups[2].Value;
                string noun = FormatButtonNoun(match.Groups[3].Value, usedController);
                return label + sep + noun;
            });
        }

        if (hasButtonWord)
        {
            result = VanillaNamedButtonRegex.Replace(result, match =>
            {
                string semantic = match.Groups[1].Value;
                if (!TryMapSemanticToken(semantic, out var snesButton, out _))
                    return match.Value;

                string label = ResolveButtonLabel(snesButton, isPauseMenu: false, out bool usedController);
                string sep = match.Groups[2].Value;
                string noun = FormatButtonNoun(match.Groups[3].Value, usedController);
                return label + sep + noun;
            });
        }

        if (hasControlPad)
        {
            bool useController = ShouldUseController();

            result = VanillaDirOnPadRegex.Replace(result, match =>
            {
                string dirToken = match.Groups[1].Value;
                string middle = match.Groups[2].Value;
                string padSep = match.Groups[3].Value;

                string dirLabel = dirToken;
                if (!useController && TryMapSemanticToken(dirToken, out var dirButton, out _))
                    dirLabel = ResolveButtonLabel(dirButton, isPauseMenu: false, out _);

                string padLabel = FormatDirectionalPad(useController, padSep);
                return dirLabel + middle + padLabel;
            });

            result = VanillaControlPadRegex.Replace(result, match =>
                FormatDirectionalPad(useController, match.Groups[1].Value));
        }

        if (result == text)
            return result;

        return ReflowOverflowingPages(text, result);
    }

    private static string ReflowOverflowingPages(string original, string modified)
    {
        // Only pre-formatted SNES ROM dialogues (containing explicit [1]/[2]/[3]/[Scroll] breaks)
        // need reflowing; unformatted strings are auto-wrapped by Triforge's own layout engine.
        if (!LineBreakTagRegex.IsMatch(original))
            return modified;

        var origParts = PageBreakRegex.Split(original);
        var modParts = PageBreakRegex.Split(modified);
        if (origParts.Length != modParts.Length)
            return modified;

        bool anyReflowed = false;
        for (int i = 0; i < modParts.Length; i += 2)
        {
            if (modParts[i] == origParts[i])
                continue;

            if (!HasGrownOverflowingLine(origParts[i], modParts[i]))
                continue;

            modParts[i] = ReflowPage(modParts[i], isFirstPage: i == 0);
            anyReflowed = true;
        }

        return anyReflowed ? string.Concat(modParts) : modified;
    }

    private static bool HasGrownOverflowingLine(string origPage, string modPage)
    {
        var origLines = LineBreakTagRegex.Split(origPage);
        var modLines = LineBreakTagRegex.Split(modPage);
        for (int i = 0; i < modLines.Length; i++)
        {
            int modLen = VisibleLength(modLines[i]);
            if (modLen <= SafeLineMaxChars)
                continue;

            int origLen = i < origLines.Length ? VisibleLength(origLines[i]) : 0;
            if (modLen > origLen)
                return true;
        }
        return false;
    }

    internal static int VisibleLength(string line)
    {
        if (string.IsNullOrEmpty(line))
            return 0;

        int len = 0;
        int pos = 0;
        foreach (Match m in InlineTagRegex.Matches(line))
        {
            len += m.Index - pos;
            string tag = m.Value;
            if (string.Equals(tag, "[Name]", StringComparison.Ordinal))
                len += 6;
            else if (!ZeroWidthTagRegex.IsMatch(tag))
                len += 1;
            pos = m.Index + m.Length;
        }
        len += line.Length - pos;
        return len;
    }

    private static string ReflowPage(string page, bool isFirstPage)
    {
        string prefix = "";
        var leadMatch = LeadingControlTagsRegex.Match(page);
        if (leadMatch.Success)
        {
            prefix = leadMatch.Value;
            page = page[leadMatch.Length..];
        }

        string suffix = "";
        var trailMatch = TrailingControlTagsRegex.Match(page);
        if (trailMatch.Success)
        {
            suffix = trailMatch.Value;
            page = page[..^trailMatch.Length];
        }

        string flat = LineBreakTagRegex.Replace(page, " ");
        flat = flat.Replace(". )", ".)", StringComparison.Ordinal);
        flat = flat.Replace("? )", "?)", StringComparison.Ordinal);
        flat = flat.Replace("! )", "!)", StringComparison.Ordinal);
        var words = flat.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return prefix + suffix;

        var lines = new List<string>();
        string current = words[0];
        for (int i = 1; i < words.Length; i++)
        {
            string candidate = current + " " + words[i];
            if (VisibleLength(candidate) <= ReflowTargetChars)
            {
                current = candidate;
            }
            else
            {
                lines.Add(current);
                current = words[i];
            }
        }
        lines.Add(current);

        var sb = new System.Text.StringBuilder();
        sb.Append(prefix);
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0)
            {
                if (isFirstPage && i == 1)
                    sb.Append("[2]");
                else if (isFirstPage && i == 2)
                    sb.Append("[3]");
                else if (i % 3 == 0)
                    sb.Append("[Waitkey][Scroll]");
                else
                    sb.Append("[Scroll]");
            }
            sb.Append(lines[i]);
        }
        sb.Append(suffix);
        return sb.ToString();
    }

    private string ResolveButtonLabel(Buttons snesButton, bool isPauseMenu, out bool usedController)
    {
        bool useController = ShouldUseController();
        if (isPauseMenu)
        {
            usedController = useController;
            var inputs = _source.GetMenuBindings(useController);
            if (inputs != null && inputs.Count > 0)
                return string.Join(" + ", inputs.Select(i => FormatInput(i.Name, i.ControllerName, useController)));
            return useController ? "R3" : "Esc";
        }

        if (TryGetBinding(snesButton, useController, out string name, out string controllerName))
        {
            usedController = useController;
            return FormatInput(name, controllerName, useController);
        }

        bool fallbackController = !useController;
        if (TryGetBinding(snesButton, fallbackController, out name, out controllerName))
        {
            usedController = fallbackController;
            return FormatInput(name, controllerName, fallbackController);
        }

        usedController = useController;
        return FormatSnesClassic(snesButton, isPauseMenu: false);
    }

    private bool TryGetBinding(Buttons button, bool controller, out string name, out string controllerName)
    {
        if (controller)
        {
            var binding = _source.GetControllerBinding(button);
            if (binding != null)
            {
                name = binding.Value.Name;
                controllerName = binding.Value.ControllerName;
                return true;
            }
        }
        else
        {
            var kbName = _source.GetKeyboardName(button);
            if (!string.IsNullOrEmpty(kbName))
            {
                name = kbName;
                controllerName = null;
                return true;
            }
        }

        name = null;
        controllerName = null;
        return false;
    }

    private static string FormatButtonNoun(string originalNoun, bool usedController)
    {
        if (usedController)
            return originalNoun;

        return originalNoun == "BUTTON" ? "KEY" : "key";
    }

    private string FormatDirectionalPad(bool useController, string sep, bool spanish = false)
    {
        if (useController)
        {
            if (spanish)
                return "Cruceta";

            return ResolveControllerFamily() == PromptStyle.Nintendo
                ? "Control" + sep + "Pad"
                : "D-Pad";
        }

        string up    = NormalizeKeyToken(_source.GetKeyboardName(Buttons.Up));
        string left  = NormalizeKeyToken(_source.GetKeyboardName(Buttons.Left));
        string down  = NormalizeKeyToken(_source.GetKeyboardName(Buttons.Down));
        string right = NormalizeKeyToken(_source.GetKeyboardName(Buttons.Right));

        if (IsArrowKey(up, "UP", "↑") &&
            IsArrowKey(down, "DOWN", "↓") &&
            IsArrowKey(left, "LEFT", "←") &&
            IsArrowKey(right, "RIGHT", "→"))
        {
            return spanish ? "teclas de flecha" : "Arrow" + sep + "Keys";
        }

        if (up == "W" && left == "A" && down == "S" && right == "D")
            return spanish ? "teclas WASD" : "WASD" + sep + "keys";

        if (IsSingleAlphaNum(up) && IsSingleAlphaNum(left) && IsSingleAlphaNum(down) && IsSingleAlphaNum(right))
            return spanish ? $"teclas {up}/{left}/{down}/{right}" : $"{up}/{left}/{down}/{right}{sep}keys";

        return spanish ? "teclas de dirección" : "movement" + sep + "keys";
    }

    private static string NormalizeKeyToken(string name) =>
        string.IsNullOrWhiteSpace(name) ? "" : name.Trim().ToUpperInvariant();

    private static bool IsArrowKey(string normalized, string word, string symbol) =>
        normalized == word || normalized == $"{word} ARROW" || normalized == symbol;

    private static bool IsSingleAlphaNum(string s) =>
        s.Length == 1 && char.IsLetterOrDigit(s[0]);

    private static bool IsDirectionalPadToken(string token) =>
        token.ToLowerInvariant() is "dpad" or "pad" or "controlpad" or "cruceta";

    private bool ShouldUseController()
    {
        if (Style == PromptStyle.Keyboard)
            return false;
        if (Style is PromptStyle.Xbox or PromptStyle.PlayStation or PromptStyle.Nintendo)
            return true;

        if (!_source.HasConnectedController)
            return false;

        return _lastUsedController;
    }

    private PromptStyle ResolveControllerFamily()
    {
        if (Style is PromptStyle.Xbox or PromptStyle.PlayStation or PromptStyle.Nintendo)
            return Style;

        var controllers = _source.ConnectedControllers;
        if (controllers != null)
        {
            foreach (var name in controllers)
            {
                if (string.IsNullOrEmpty(name))
                    continue;
                var lower = name.ToLowerInvariant();
                if (lower.Contains("playstation") || lower.Contains("dualshock") || lower.Contains("dualsense") || lower.Contains("ps4") || lower.Contains("ps5") || lower.Contains("sony"))
                    return PromptStyle.PlayStation;
                if (lower.Contains("nintendo") || lower.Contains("switch") || lower.Contains("pro controller") || lower.Contains("joy-con") || lower.Contains("snes"))
                    return PromptStyle.Nintendo;
            }
        }

        return PromptStyle.Xbox;
    }

    private string FormatInput(string name, string controllerName, bool isController)
    {
        if (!isController)
        {
            // '[' and ']' are control-tag delimiters in Triforge dialogues; spell them out safely.
            return name switch
            {
                "[" => "LBracket",
                "]" => "RBracket",
                "OemBackslash" => "\\",
                "LeftWindows" or "RightWindows" => "Win",
                _ => name ?? ""
            };
        }

        var raw = controllerName ?? name;
        var family = ResolveControllerFamily();

        return family switch
        {
            PromptStyle.PlayStation => raw switch
            {
                "A" => "✕",
                "B" => "○",
                "X" => "□",
                "Y" => "△",
                "Lb" => "L1",
                "Rb" => "R1",
                "L2" => "L2",
                "R2" => "R2",
                "Back" => "Share",
                "Start" => "Options",
                _ => name ?? ""
            },
            PromptStyle.Nintendo => raw switch
            {
                "A" => "B",
                "B" => "A",
                "X" => "Y",
                "Y" => "X",
                "Lb" => "L",
                "Rb" => "R",
                "L2" => "ZL",
                "R2" => "ZR",
                "Back" => "-",
                "Start" => "+",
                _ => name ?? ""
            },
            _ => raw switch
            {
                "Lb" => "LB",
                "Rb" => "RB",
                "L2" => "LT",
                "R2" => "RT",
                "Back" => "View",
                "Start" => "Menu",
                _ => name ?? ""
            }
        };
    }

    private static string FormatSnesClassic(Buttons button, bool isPauseMenu)
    {
        if (isPauseMenu)
            return "Start";

        return button switch
        {
            Buttons.A => "A",
            Buttons.B => "B",
            Buttons.X => "X",
            Buttons.Y => "Y",
            Buttons.L => "L",
            Buttons.R => "R",
            Buttons.Start => "Start",
            Buttons.Select => "Select",
            Buttons.Up => "Up",
            Buttons.Down => "Down",
            Buttons.Left => "Left",
            Buttons.Right => "Right",
            _ => button.ToString()
        };
    }

    private bool TryMapSemanticToken(string token, out Buttons button, out bool isPauseMenu)
    {
        isPauseMenu = false;
        switch (token.ToLowerInvariant())
        {
            case "a":
            case "action":
            case "accion":
            case "dash":
            case "correr":
            case "lift":
            case "levantar":
                button = Buttons.A;
                return true;

            case "b":
            case "sword":
            case "espada":
            case "attack":
            case "atacar":
                button = Buttons.B;
                return true;

            case "slotx":
                button = Buttons.X;
                return true;

            case "x":
            case "map":
            case "mapa":
                button = _source.IsItemEquippedOnX ? Buttons.Select : Buttons.X;
                return true;

            case "y":
            case "item":
            case "objeto":
                button = Buttons.Y;
                return true;

            case "l":
                button = Buttons.L;
                return true;

            case "r":
                button = Buttons.R;
                return true;

            case "start":
            case "inventory":
            case "inventario":
            case "menu":
                button = Buttons.Start;
                return true;

            case "select":
            case "save":
            case "guardar":
                button = Buttons.Select;
                return true;

            case "pause":
            case "pausa":
                button = Buttons.Start;
                isPauseMenu = true;
                return true;

            case "up":
            case "arriba":
                button = Buttons.Up;
                return true;

            case "down":
            case "abajo":
                button = Buttons.Down;
                return true;

            case "left":
            case "izquierda":
                button = Buttons.Left;
                return true;

            case "right":
            case "derecha":
                button = Buttons.Right;
                return true;

            default:
                button = default;
                return false;
        }
    }
}
