# CozyTitle

Instructions for AI coding agents (Claude Code, Codex, Antigravity) working in this repo. One file for all of them:
Claude Code reads it through `CLAUDE.md`, and Codex and Antigravity read it directly.
This repo is public, so nothing private goes in here.

CozyTitle is a public FFXIV Dalamud plugin, under the MIT license, shown in game as by "Mihko". It lets a friend who has
been approved set your Honorific title.

## Layout

- `CozyTitle/`: the plugin (Dalamud API 15, `Dalamud.NET.Sdk/15.0.0`, .NET 10).
  - `Plugin.cs`: services, the `/cozytitle` command, startup and unloading.
  - `GameLoop.cs`: what happens every frame. Connects the client and `TitleKeeper` to the game, and prints to chat.
  - `HonorificLink.cs`: the only code that talks to Honorific. Main thread only, own character only.
  - `AskMenu.cs`: the target and right-click menu. `RequestWindow.cs`: the popup and list for answering requests.
  - `MainWindow.cs`: the window and its tabs. `Ui.cs`: text drawing that's safe for other people's text.
  - `TitleEditor.cs`: the editor. `TitleDraft.cs`: what's in it, including switched-off choices.
  - `TitlePreview.cs`: draws the preview with Dalamud's SeString renderer.
  - `Configuration.cs`: saved window settings. The key, titles and errands are in `connection.json` (see `SavedData.cs`).
- `CozyTitle.Client/`: the plugin's side of the connection, with no game parts, so the checks can run it.
  - `TitleClient.cs`: the connection and everything the user can do with it. `ClientView.cs`: the picture the window draws.
  - `ServerApi.cs`: one method per server address. `Retry.cs`: growing delays. `SavedData.cs`: what's kept between sessions.
  - `TitleKeeper.cs`: when to put the title back on. `RequestPrompts.cs`: when a request may open its window.
- `CozyTitle.Core/`: code with no game parts, shared by the plugin and the server so both agree: the title format, its rules
  (`TitleRules.cs`), the gradient math (`Gradients.cs`), and every message between them (`Messages.cs`).
- `CozyTitle.Server/`: the server (ASP.NET Core, one SQLite file).
  - `Server.cs`: the web addresses. `Store.cs`: all the rules. `Database.cs`: tables and SQL helpers.
  - `Waiting.cs`: questions held open until something changes. `Limits.cs`: rate limits, in memory only.
  - `Program.cs`: runs it, plus the `status`, `backup` and `release` commands. `Options.cs`: settings.
- `CozyTitle.Checks/`: automated checks. Simulated players and real clients use a real server over HTTP, also over a connection
  that drops. Prints PASS or FAIL.
- `CozyTitle.TestFriend/`: a pretend second player for testing alone, controlled by typing. `playtest.ps1` starts it and the
  server.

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
- `Try on me` (`DrawTryOnMe` in `MainWindow.cs`, `TryingOn` in `GameLoop.cs`) is for development. Remove it before the first
  release. The Development section shows only for dev plugins and can stay.
- Never collect or send content IDs, account IDs or plugin lists.
- User-facing text: plain, specific words.

## How the plugin's connection works

- It connects by itself when a character logs in. There is no first-run or data notice in the plugin, on purpose: what's stored is
  explained in the README. The key is saved before the server hears it.
- After "Delete my data" it stays disconnected (`SavedData.Disconnected`), or the next login would sign the user up again.
- **Listening:** one held-open question for the state, asked again forever. The server's answer replaces everything we knew,
  except what it hasn't heard from us yet.
- **Errands:** everything the user does goes in a line in the saved file, and leaves it only once the server has answered. So
  every errand must be safe to repeat. A send keeps its ID. Ask and send expire after a day; clear, revoke and block never do.
- Clearing, blocking and the off switch work locally first. `CharacterMemory.Cleared` keeps a title from coming back while the
  server doesn't know yet.
- Buttons call `TitleClient`, which returns at once. No network on the main thread. The window only reads `ClientView`.
- A dropped connection is normal: one log line per drop, a note in the window, nothing in chat.
- Never log or print the key. Never show a blocked person anything other than "Request sent".

## How the server works

- **State, not events.** `GET /v1/state/{character}` returns everything that player's plugin needs, or waits up to 50 seconds
  for a change. A plugin that missed something gets it all with the next answer.
- Every send has an ID, and every title a revision. A repeated ID returns the first result. Clearing names the revision, so a
  late message can't remove a newer title.
- The server checks every rule itself and never trusts the plugin. A refusal is a `Refused` thrown in `Store.cs`, which also
  undoes anything half done.
- A blocked person's request is saved as `ignored` and shown to them as pending. Don't let anything reveal the difference.
- Names and titles never go in the log. Player names must pass `PlayerNames.IsValid`, so nobody can send text as a name.
- When something stored changes, update "What the server stores" in `README.md`.
- To run it locally: `dotnet run --project CozyTitle.Server` (port 5210, data in `data/`, which git ignores). `COZYTITLE_LISTEN`
  and `COZYTITLE_DATA` change those.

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
