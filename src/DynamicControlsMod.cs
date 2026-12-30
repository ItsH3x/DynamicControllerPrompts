using System.Reflection;
using Triforge.Api;

namespace TriforgeDynamicControls;

/// <summary>
/// Standalone Triforge mod that detects the active input device (keyboard, Xbox, PlayStation, Nintendo)
/// and updates both the classic SNES Start item menu button icons (in native 2bpp VRAM, passing through xBRZ/CRT)
/// and live control prompts in game dialogues (both {btn:...} tokens and unmodified ROM dialogues).
/// Works standalone with any ROM language and interoperates cleanly with Multi-Language Localization (MultiLanguageLocalization).
/// </summary>
public sealed class DynamicControlsMod : Mod
{
    public override string Id => "DynamicControllerPrompts";
    public override string Name => "Dynamic Controller Prompts";
    public override Version Version => new(1, 0, 0);
    public override string Author => "ItsH3x";
    public override string Website => "https://github.com/ItsH3x/DynamicControllerPrompts";
    public override string Description => IsSpanishUi()
        ? "Íconos de teclado y control en vivo en el menú Start, slots del HUD y prompts dinámicos en diálogos."
        : "Live keyboard/controller button icons in the Start menu, overworld HUD slots, and dynamic dialogue prompts.";

    private const string SettingEnabled = "Enabled";
    private const string SettingStartMenuIcons = "StartMenuIcons";
    private const string SettingReplaceVanillaPrompts = "ReplaceVanillaPrompts";
    private const string SettingPromptStyle = "PromptStyle";

    private readonly DynamicControlResolver _controls = new();
    private readonly DynamicStartButtons _startButtons = new();
    private readonly DynamicHudSlotLabels _hudSlots = new();
    private bool _startMenuIconsEnabled = true;
    private bool _dialogueGlyphsRegistered;

    private static MethodInfo _triforgeSayMethod;

    public override void LoadServer(ModServer server)
    {
        // Purely client-side visual/input presentation.
    }

    public override void Load(ModContext context)
    {
        _controls.Enabled = context.Settings.Get(SettingEnabled, true);
        _controls.ReplaceVanillaPrompts = context.Settings.Get(SettingReplaceVanillaPrompts, true);
        _controls.Style = (PromptStyle)context.Settings.Get(SettingPromptStyle, (int)PromptStyle.Auto);
        _startMenuIconsEnabled = context.Settings.Get(SettingStartMenuIcons, true);

        EnsureDialogueGlyphsRegistered(context);

        // Track active input device (keyboard vs controller) every frame
        Game.Events.Input.Read.Subscribe(_ => _controls.UpdateActiveDevice());

        // Update overworld HUD extra-slot labels (L / R / X boxes) before ButtonItems.Draw() for 0-frame responsiveness
        Game.Events.Frame.Starting.Subscribe(_ =>
        {
            if (_controls.Enabled && _startMenuIconsEnabled)
                _hudSlots.Update(_controls);
        });

        // Render live 8x16 2bpp VRAM button icons in the classic SNES Start item menu
        // and keep overworld HUD extra-slot labels synced after input changes
        Game.Events.Frame.Ended.Subscribe(_ =>
        {
            if (_controls.Enabled && _startMenuIconsEnabled)
            {
                _startButtons.UpdateVram(_controls);
                _hudSlots.Update(_controls);
            }
        });

        // Resolve {btn:...} tokens and unmodified ROM button prompts live whenever a dialogue box opens
        Game.Events.Text.Showing.Subscribe(e =>
        {
            if (string.IsNullOrEmpty(e.Text))
                return;

            EnsureDialogueGlyphsRegistered(context);
            e.Text = _controls.Resolve(e.Text);
        });

        RegisterMenu(context);
        context.Log("DynamicControllerPrompts loaded (live Start-menu icons, HUD slot labels, and dynamic dialogue prompts).");
    }

    private void EnsureDialogueGlyphsRegistered(ModContext context)
    {
        if (_dialogueGlyphsRegistered)
            return;

        try
        {
            int added = DialogueGlyphs.RegisterControlSymbols();
            if (added > 0 || (Game.Graphics.Font.HasLetter('✕') && Game.Graphics.Font.HasLetter('+')))
            {
                _dialogueGlyphsRegistered = true;
                if (added > 0)
                    context.Log($"Registered {added} control dialogue font glyph(s).");
            }
        }
        catch
        {
            // Font may not be initialized yet; will retry on first dialogue.
        }
    }

    private void RegisterMenu(ModContext ctx)
    {
        string entryLabel = IsSpanishUi() ? "Controles dinámicos" : "Dynamic Controller Prompts";

        ctx.AddMenu(entryLabel, () =>
        {
            bool es = IsSpanishUi();
            string L(string en, string esText) => es ? esText : en;

            var styleChoices = new[]
            {
                (PromptStyle.Auto,        L("Auto (last used device)",                   "Automático (último dispositivo usado)")),
                (PromptStyle.Xbox,        L("Xbox (A / B / X / Y / LB / RB)",            "Xbox (A / B / X / Y / LB / RB)")),
                (PromptStyle.PlayStation, L("PlayStation (X / O / Square / Triangle)",   "PlayStation (X / O / Cuadrado / Triángulo)")),
                (PromptStyle.Nintendo,    L("Nintendo (A / B / X / Y / L / R)",          "Nintendo (A / B / X / Y / L / R)")),
                (PromptStyle.Keyboard,    L("Keyboard",                                  "Teclado")),
                (PromptStyle.SnesClassic, L("SNES Classic",                              "SNES clásico"))
            };

            return new ModMenu(
                    L("Dynamic Controller Prompts", "Controles dinámicos"),
                    L("Live keyboard & controller prompts", "Botones de teclado y control en vivo"))
                .Header(L("General", "General"))
                .Toggle(
                    L("Enable dynamic controls", "Activar controles dinámicos"),
                    () => _controls.Enabled,
                    v =>
                    {
                        _controls.Enabled = v;
                        ctx.Settings.Set(SettingEnabled, v);
                        if (!v)
                        {
                            _startButtons.Reset();
                            _hudSlots.Reset();
                        }
                    },
                    L(
                        "Detects your live keyboard or controller bindings for button prompts and Start menu icons.",
                        "Detecta tu teclado o control en tiempo real para los diálogos y los íconos del menú Start."))
                .Toggle(
                    L("Live Start-menu & HUD button icons", "Íconos en vivo en menú Start y HUD"),
                    () => _startMenuIconsEnabled,
                    v =>
                    {
                        _startMenuIconsEnabled = v;
                        ctx.Settings.Set(SettingStartMenuIcons, v);
                        if (!v)
                        {
                            _startButtons.Reset();
                            _hudSlots.Reset();
                        }
                    },
                    L(
                        "Replaces Start-menu icons (with authentic console colors) and overworld HUD L/R/X slot labels with your active keys or buttons in real time.",
                        "Reemplaza los íconos del menú Start (con colores de cada consola) y las etiquetas L/R/X del HUD por tus teclas o botones activos en tiempo real."),
                    () => _controls.Enabled)
                .Toggle(
                    L("Replace original ROM prompts", "Reemplazar prompts de la ROM original"),
                    () => _controls.ReplaceVanillaPrompts,
                    v =>
                    {
                        _controls.ReplaceVanillaPrompts = v;
                        ctx.Settings.Set(SettingReplaceVanillaPrompts, v);
                    },
                    L(
                        "Replaces [A]/[B]/[X]/[Y], Start/Select Button, and Control Pad prompts in unmodified ROM dialogues with your active keys or buttons.",
                        "Reemplaza [A]/[B]/[X]/[Y], Start/Select Button y Control Pad en los diálogos originales sin modificar la ROM."),
                    () => _controls.Enabled)
                .Choice(
                    L("Button style", "Estilo de botones"),
                    styleChoices,
                    () => _controls.Style,
                    s =>
                    {
                        _controls.Style = s;
                        ctx.Settings.Set(SettingPromptStyle, (int)s);
                        if (s == PromptStyle.SnesClassic)
                        {
                            _startButtons.Reset();
                            _hudSlots.Reset();
                        }
                    },
                    L(
                        "Choose how buttons are named and drawn, or leave on Auto to switch live as you play.",
                        "Elige cómo mostrar los botones, o déjalo en Automático para cambiar en vivo mientras juegas."),
                    () => _controls.Enabled);
        });
    }

    private static bool IsSpanishUi()
    {
        try
        {
            if (_triforgeSayMethod == null)
            {
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    var langType = asm.GetType("Triforge.Language");
                    if (langType == null)
                        continue;

                    _triforgeSayMethod = langType.GetMethod(
                        "Say",
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                        null,
                        new[] { typeof(string) },
                        null);
                    if (_triforgeSayMethod != null)
                        break;
                }
            }

            if (_triforgeSayMethod == null)
                return false;

            return IsSpanishTranslation("Keyboard", "Teclado")
                || IsSpanishTranslation("Options", "Opciones")
                || IsSpanishTranslation("Controls", "Controles")
                || IsSpanishTranslation("Language", "Idioma");
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSpanishTranslation(string english, string expectedSpanish)
    {
        string translated = _triforgeSayMethod.Invoke(null, new object[] { english }) as string;
        return string.Equals(translated, expectedSpanish, StringComparison.OrdinalIgnoreCase);
    }
}
