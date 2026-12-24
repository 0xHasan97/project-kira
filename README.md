# KIRA — a Windows AI assistant that combines Nyx, ITACHI and Voxa

KIRA is a personal AI assistant for Windows 10/11 (x64). It shows the **original Nyx bar** (Rust + Direct3D 11), the **original ITACHI eye** (C# + Direct3D 11) and speaks/dictates with **Voxa-style** voice input. KIRA itself is the engine: it runs the agent, tools, approvals, memory, keys and settings.

## What is inside

| Part | Source | What it does |
| --- | --- | --- |
| Nyx bar | `components/nyx-bar/nyx.exe` (built from Nyx `bar/`) | The original liquid-glass bar with orb, input pill, answer card, `/settings` rows and tray icon. Renders with Nyx's own `hud.hlsl`. |
| ITACHI eye | `components/itachi-eye/ItachiSpatial.exe` + `assets/` (built from ITACHI `Itachi.Spatial`) | The original eye overlay with `Fx.hlsl`: boot sequence, gaze, Sharingan / Original eye, deep mode, voice ring, cockpit panels, rest (minimized) state. |
| KIRA engine | `src/Kira.App` (.NET 10, WPF) | Agent loop, screen capture, voice, dictation, approvals, memory, settings window, local MCP server, update check. |

## Features

- Ask tasks by text on the Nyx bar or by voice (`Ctrl+Alt+V` talk, `Ctrl+Alt+D` dictation).
- Cloud models from **Google Gemini**, **OpenAI**, **OpenRouter**, **Fireworks** or **Groq**, or a local model / Ollama endpoint.
- Paste an API key in Settings: KIRA detects the service from the key, sets the base URL, asks the service for its model list, and picks the chat, vision and speech model (same rules as ITACHI).
- Speech-to-text with local `whisper-cli` or cloud (Gemini speech, or Groq `whisper-large-v3-turbo`).
- Keys are stored encrypted with Windows DPAPI for the current user only. They are never written to `config.json`.
- Approval gate for risky actions, audit ledger, memory, screen reading, Google connectors (owner's own OAuth client).
- Check for updates from Settings (reads the latest GitHub release) or automatically at start.
- Voxa-style dictation: hold or toggle hotkey, speak, text lands at the cursor; styles Clean / Email / Chat / AI prompt / Notes / Raw, wake command, dictionary and snippets.

## Install

Download **`KIRA-Setup.msi`** from the [Releases](https://github.com/0xHasan97/project-kira/releases/latest) page and run it.

- Installs for the current user (no admin rights needed) into `%LocalAppData%\KIRA`.
- Creates Start Menu and Desktop shortcuts, and an entry in Windows "Installed apps" for uninstall.
- The MSI carries everything: `KIRA.exe`, the Nyx bar and the ITACHI eye with their assets.

First run: open **KIRA Settings** from the tray icon, paste your API key, and press **Save**. KIRA checks the key and picks a working model.

## Hotkeys

| Keys | Action |
| --- | --- |
| `Ctrl+Space` | Show or hide the Nyx bar (ITACHI Spatial also uses some `Ctrl+Alt+…` keys) |
| `Ctrl+Shift+Space` | Voice mode on the Nyx bar |
| `Ctrl+Alt+Space` | Open KIRA input (when KIRA's own bar is shown) |
| `Ctrl+Alt+V` | Talk to KIRA |
| `Ctrl+Alt+D` | Dictate at the cursor |
| `Ctrl+Alt+End` / `F12` | Emergency stop |
| `Ctrl+Alt+Shift…` ITACHI eye keys | See ITACHI `App.cs` (`V`, `X`, `P`, `Y`, `N`, `H`) |

## Settings

Open from the tray icon or by typing `/settings` in the Nyx bar (Nyx rows) and the KIRA Settings window (all sections):

- **AI Provider**: provider, base URL, API key (auto-detect + model fetch), model picker, vision model, speech model.
- **Screen Capture**, **Voice Profile**, **Toggles** (sound, offline only, local speech, local `.gguf` model, hands-free, discipline).
- **Updates**: "Check for updates" button, optional manifest URL, auto-check switch, open release page.
- **ITACHI optical core**, **Voxa dictation**, **Connectors** (Google client ID/secret).

## Build from source

Requirements: Windows 10/11 x64, .NET 10 SDK. To rebuild the bundled originals you also need Rust (GNU target works without Visual Studio) and, for the MSI, the WiX tool.

```powershell
# KIRA engine
dotnet build project-kira.slnx -c Release
dotnet publish src/Kira.App/Kira.App.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish

# Nyx bar (original Rust source)
cargo build --release --target x86_64-pc-windows-gnu   # in Nyx bar/
# copy target/x86_64-pc-windows-gnu/release/nyx.exe to components/nyx-bar/nyx.exe

# ITACHI eye (original C# source)
dotnet publish Itachi.Spatial.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o components/itachi-eye
# copy ITACHI assets/ next to it

# MSI (WiX v5+)
dotnet tool install --global wix
wix build installer/msi/Kira.wxs -b stage=publish/msi-stage -o publish/KIRA-Setup.msi -arch x64
```

Smoke checks:

```powershell
dotnet run --project tools/P1Smoke/P1Smoke.csproj -c Release
dotnet run --project tools/P2Smoke/P2Smoke.csproj -c Release
dotnet run --project tools/P3Smoke/P3Smoke.csproj -c Release
```

## Project layout

```
src/Kira.App            WPF app, tray, settings, Nyx bar bridge host (ComponentsHost.cs)
src/Kira.Core           config, DPAPI secrets, model catalog, update service
src/Kira.Agent          agent loop, LLM client, tools, MCP server
src/Kira.Voice          voice service, dictation, Gemini/Groq speech, sound cues
src/Kira.Avie           older WPF eye renderer (fallback)
src/Kira.Guard|Store|Screen|Input   approvals, SQLite store, capture, input
components/nyx-bar      original Nyx bar exe
components/itachi-eye   original ITACHI eye exe + assets
installer/              MSI source (WiX) and legacy self-extracting setup
tools/                  smoke tests, previews, benchmarks
PLAN.md                 build plan, decisions and verification log
```

## Security and privacy

- API keys are encrypted with Windows DPAPI (current user) under `%AppData%\KIRA\secrets`.
- The local bridge listens on `127.0.0.1` only and requires a per-run bearer token.
- Cloud requests are refused when **Offline only** is on. Local models and whisper stay on this PC.
- Actions such as typing, deleting files and payments go through the approval gate unless the owner changes it.

## Credits and licenses

KIRA combines and adapts three open projects. Their source was used under their own licenses:

- **Nyx** — bar (Rust, Direct3D 11) — MIT.
- **ITACHI** — eye engine, `Fx.hlsl`, sounds, Anek and Oxanium fonts (OFL) — MIT.
- **Voxa** — dictation flow and Groq Whisper path (whisper-large-v3-turbo) — MIT.

Geist font: SIL Open Font License (see `GEIST-LICENSE.txt` in the Nyx source).
