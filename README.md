# Dynamic Controller Prompts

![Dynamic Controller Prompts](package/banner.png)

Standalone mod for **[Triforge](https://github.com/Lejiww/Triforge)** that detects in real time whether you are playing on **keyboard** or **controller** (Xbox, PlayStation, Nintendo) and updates the classic SNES Start menu icons & colors, overworld HUD extra-slot labels, and in-game dialogue prompts.

## Features

1. **Live 2bpp VRAM Start-menu button icons & console-accurate menu colors (`Y`, `X`, `L`, `R`, and `A`/Do):**
   - Rendered directly in native SNES 2bpp VRAM (passes cleanly through xBRZ/CRT filters with zero overlays).
   - Matches each console's authentic button colors on the button icons, Start-menu box frames, and flashing selection rings (including the bottle submenu): `PlayStation` (`△` green / `○` red / `✕` blue / `□` pink-magenta), `Xbox` (`Y` yellow / `B` red / `A` green / `X` blue), `Nintendo` (`X` blue / `A` red / `B` yellow / `Y` green), without recoloring any inventory item icons.
   - Preserves Nintendo's original ROM tiles for `Y`, `X`, and `A` (immune to save states).
   - Custom 8×16 bold glyphs for letters, digits `0–9`, `+`, `-`, `?`, geometric 1:1 PlayStation symbols (`✕`, `○`, `□`, `△`), universal keyboard keycaps (`↵`, `␣`, `⇧`, `⇥`, `⌫`, `↑`, `↓`, `←`, `→`), and a 3×5 micro-font for 2-character bindings (`LB`, `RB`, `L1`, `R1`, `CT`, `AL`, etc.).
2. **Live overworld HUD extra-slot labels (`L`, `R`, `X` item boxes):**
   - Replaces Triforge's `L`, `R`, and `X` HUD overlay labels in real time with your actual keyboard keys or controller bindings (`LB`/`RB`, `L1`/`R1`, `LT`/`RT`, `L2`/`R2`, `✕`/`○`/`□`/`△`, etc.) at native `10×10` outlined resolution so they stay anchored cleanly in widescreen HUD layouts with console-accurate face-button colors.
3. **Dynamic prompts in unmodified ROM dialogues (any ROM language):**
   - Live replacement of `[A]`, `[B]`, `[X]` (mapped to `Map`, including Triforge's `SwitchLR` detection when an item is equipped on `X`), `[Y]`, `[L]`, `[R]`, `Start Button`, `Select Button`, and `Control Pad`.
   - Adapts phrasing naturally to the active device: `WASD keys`, `Arrow Keys`, custom directional keys, or `D-Pad`, and swaps `Button` → `key` on keyboard while preserving SNES line breaks (`[2]`, `[3]`, `[Scroll]`) and auto-reflowing lines that exceed 30 characters.
   - Registers native pixel-art PlayStation symbols (`✕`, `○`, `□`, `△`) and missing keyboard/Nintendo glyphs (`+`, `*`, `/`, `\`, `=`, `;`, `:`, `` ` ``) into the SNES dialogue font.
   - Leaves directional road signs (`[Up]`, `[Down]`, `[Left]`, `[Right]`) and `SNES Classic` mode completely untouched.
4. **Semantic `{btn:...}` placeholder resolver for localization & custom mods:**
   - Resolves `{btn:Map}`, `{btn:Action}`, `{btn:Item}`, `{btn:Sword}`, `{btn:SlotX}`, `{btn:L}`, `{btn:R}`, `{btn:Start}`, `{btn:Select}`, `{btn:Pause}`, `{btn:Dpad}` and Spanish aliases (`Mapa`, `Accion`, `Objeto`, `Espada`, `Cruceta`, etc.).
   - Coexists cleanly with **[Multi-Language Localization](https://github.com/ItsH3x/MultiLanguageLocalization)** (`MultiLanguageLocalization`) without VRAM tile collisions.
5. **Bilingual in-game mod menu:**
   - Displays in English by default and automatically switches to Latin American Spanish (`es-419`) when Triforge's UI menus are set to Spanish.

## Options (In-Game Menu)

- **Enable dynamic controls** — master toggle.
- **Live Start-menu & HUD button icons** — toggles the live Start-menu 2bpp VRAM icons/colors and overworld HUD `L`/`R`/`X` slot labels.
- **Replace original ROM prompts** — toggles live prompt replacement on unmodified ROM dialogues.
- **Button style** — `Auto (last used device)`, `Xbox`, `PlayStation`, `Nintendo`, `Keyboard`, or `SNES Classic`.

## Build

Requires **.NET 9 SDK** and a local Triforge installation (`Triforge.Api.dll` and `MonoGame.Framework.dll`):

```bash
dotnet build TriforgeDynamicControls.csproj -c Release
```

By default, the `.csproj` looks for the Linux Flatpak user installation under `$(HOME)/.local/share/flatpak/app/io.github.lejiww.triforge/current/active/files/lib/triforge`. To build against a custom installation path:

```bash
dotnet build TriforgeDynamicControls.csproj -c Release -p:TriforgeLibDir=/path/to/triforge
```

## License

Released under the [MIT License](LICENSE). Third-party open-source font credits for the package artwork are listed in [CREDITS.txt](CREDITS.txt).
