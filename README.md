# Presence

A lightweight Windows tray and desktop app that reads the window you are currently working in and updates your Discord Rich Presence automatically.

## What it detects

- **Editors and IDEs**: VS Code, Antigravity, Cursor, Windsurf, Visual Studio, and JetBrains IDEs. Shows the folder or workspace name and optionally the active file.
- **Creative and AI desktop apps**: Blender (active `.blend` scene), Figma, Claude Desktop, Codex, Unity, Godot, Obsidian, Notion, and FL Studio.
- **Terminal CLIs**: Claude Code, Codex CLI, and Neovim when running inside Windows Terminal, PowerShell, or `cmd`. Reads the process working directory to show the project folder name.
- **Browsers (opt-in)**: Disabled by default. When enabled in the **Browser** tab, detects sites like YouTube, YouTube Music, Twitch, Netflix, Spotify Web, and GitHub across Chrome, Edge, Firefox, Brave, Opera, Vivaldi, and Zen. Incognito / Private windows are always skipped and immediately clear browser presence.
- **Custom apps**: Add any running window from the **Add App** dialog, choose a logo URL or preset icon, and customize the `Details` / `State` templates or per-app Discord Client ID.

## Setup

Presence ships with a built-in default Discord Application ID and uses Discord's `status_display_type` field so each app (VS Code, Antigravity, Claude, Codex, Blender, Figma, YouTube, and custom rules) shows its own name on your Discord profile without registering separate Discord Developer Portal apps.

To use your own Application ID, set **Default Discord Client ID** in **Settings** or set a per-app **Custom Discord Client ID** on any rule.

## Download

Grab the standalone `Presence.exe` (or the source zip) from [Releases](https://github.com/iceefruit/Discord-Activities/releases).

## Build and run

Requires the .NET 9 SDK on Windows.

```powershell
dotnet build
dotnet run
```

To publish a single standalone executable:

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

## Configuration

Settings and app rules are saved to `%APPDATA%\Presence\config.json`. You can open that folder directly from the **Settings** tab or reset the app list back to defaults without losing your Client ID.
