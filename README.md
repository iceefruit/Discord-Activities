# Presence

A lightweight Windows tray and desktop app that reads the window you are currently working in and updates your Discord Rich Presence automatically.

## What it detects

- **Editors and IDEs**: VS Code, Antigravity, Cursor, Windsurf, Visual Studio, and JetBrains IDEs. Shows the folder or workspace name and optionally the active file.
- **Creative and AI desktop apps**: Blender (active `.blend` scene), Figma, Claude Desktop, Codex, Unity, Godot, Obsidian, Notion, and FL Studio.
- **Terminal CLIs**: Claude Code, Codex CLI, and Neovim when running inside Windows Terminal, PowerShell, or `cmd`. Reads the process working directory to show the project folder name.
- **Browsers (opt-in)**: Disabled by default. When enabled in the **Browser** tab, detects sites like YouTube, YouTube Music, Twitch, Netflix, Spotify Web, and GitHub across Chrome, Edge, Firefox, Brave, Opera, Vivaldi, and Zen. Incognito / Private windows are always skipped and immediately clear browser presence.
- **Custom apps**: Add any running window from the **Add App** dialog, choose a logo URL or preset icon, and customize the `Details` / `State` templates or per-app Discord Client ID.

## Setup

Zero setup required. Presence ships with a built-in public Application ID and uses Discord's `status_display_type` field, so every app (VS Code, Antigravity, Claude, Codex, Blender, Figma, YouTube, and custom apps) displays its own name cleanly on your Discord profile without needing to register separate Discord Developer Portal apps.

If you want to use your own Application ID instead, you can change **Default Discord Client ID** in **Settings** or set a per-app **Custom Discord Client ID** when editing any rule.

## Build and run

Requires the .NET 9 SDK on Windows.

```powershell
dotnet build Presence.sln
dotnet test Presence.sln
dotnet run --project src\Presence\Presence.csproj
```

To publish a single standalone executable:

```powershell
dotnet publish src\Presence\Presence.csproj -c Release -r win-x64 --self-contained false
```

## Configuration

Settings and app rules are saved to `%APPDATA%\Presence\config.json`. You can open that folder directly from the **Settings** tab or reset the app list back to defaults without losing your Client ID.
