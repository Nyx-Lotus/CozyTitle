# CozyTitle

Instructions for AI coding agents (Claude Code, Codex, Antigravity) working in this repo. One file for all of them:
Claude Code reads it through `CLAUDE.md`, and Codex and Antigravity read it directly.
This repo is public, so nothing private goes in here.

CozyTitle is a public FFXIV Dalamud plugin, under the MIT license, shown in game as by "Mihko". It lets a friend who has
been approved set your Honorific title.

## Layout

- `CozyTitle/`: the plugin (Dalamud API 15, `Dalamud.NET.Sdk/15.0.0`, .NET 10).
  - `Plugin.cs`: services, the `/cozytitle` command, startup and unloading.
  - `HonorificLink.cs`: the only code that talks to Honorific. Main thread only, own character only.
  - `MainWindow.cs`: the window and title editor. `TitleDraft.cs`: what's in the editor, including switched-off choices.
  - `TitlePreview.cs`: draws the preview with Dalamud's SeString renderer.
  - `Configuration.cs`: saved settings.
- `CozyTitle.Core/`: code with no game parts: the title format, its rules (`TitleRules.cs`) and the gradient math
  (`Gradients.cs`). The server will share it, so both sides agree on what's valid.
- `CozyTitle.Checks/`: automated checks for Core. A console app that prints PASS or FAIL.

## Build and check (Windows, .NET 10 SDK)

```powershell
dotnet build CozyTitle/CozyTitle.csproj -c Release
dotnet run --project CozyTitle.Checks
```

Every check must pass before a commit. The window, the preview and Honorific can't be checked outside the game: say so
instead of claiming they're tested.

## Rules

- **Never copy Honorific's code or its gradient color tables.** It has no license. Call its plugin interface and write the
  rest fresh. Preset colors are our own, tuned by eye.
- Never edit Honorific's saved settings. Clear a title only while ours is the one showing.
- The preview draws only inside our window, never over a character, and never calls Honorific.
- `Try on me` in `MainWindow.cs` is for development. Remove it before the first release.
- Never collect or send content IDs, account IDs or plugin lists.
- User-facing text: plain, specific words.

## Honorific facts (interface 3.2, checked against version 1.7.5.2)

- Titles set through its interface are temporary. They go at logout, and within 5 seconds of your character not being
  loaded, for example on a loading screen.
- For about a second after Honorific starts, it reports the game's own title, whatever was set.
- It ignores titles it can't use without an error, so read the title back after setting it.
- The 《 》 take the text color but not the glow. A gradient replaces the glow.
- Gradients color letter by letter, or two letters at a time above 25 characters. That splits emoji, which then show as
  placeholder symbols. The preview does the same.
- Moving gradients take a step every 75 ms. Loops are 64 steps, except Bisexual with 40.
- The Pride, Transgender, Lesbian, Bisexual, Non-binary and black presets go through their colors and back in one loop. A
  preset that only goes through once looks slower and smoother than the real one, even at the same step time.
