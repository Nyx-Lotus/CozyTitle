# CozyTitle

A Dalamud plugin for FFXIV that lets friends set each other's [Honorific](https://github.com/Caraxi/Honorific) titles.

**In development, not released yet.** The plugin and the server work together on one PC. Putting the server online comes next.

## What it does

- You ask another CozyTitle user for permission: target them, or right-click them and choose "Ask to set title". They approve
  you once, and can take it back or block you at any time.
- You design a title, see how it looks in the window, and send it.
- It stays on until they clear it, also after logging out. If they're offline, it appears when they log in.
- `/cozytitle clear` or the Clear title button takes it off, and their own Honorific title comes back.
- "Accept titles" is an off switch: it hides the title you have and refuses new ones.

## What it needs

The Honorific plugin, which is what shows the titles. CozyTitle isn't made by or affiliated with Honorific's author.

Making gradient titles is a perk for Honorific's supporters, so CozyTitle asks about that before offering gradients, like
Honorific does. You can support its author on [Ko-fi](https://ko-fi.com/Caraxi).

## What the server stores

Two plugins can't reach each other directly, so a small server passes titles along. The plugin connects to it when you
log in to a character. It stores:

- a random ID for your install, a hash of its secret key, whether you're accepting titles, and when it was last seen
- the names and home worlds of the characters you use with CozyTitle, and when each was last used
- who asked whom for permission, the answers, and who you've blocked
- the title each character has on, who set it, and whether it was delivered
- IDs of titles sent in the last 2 days, so a retry isn't counted twice

It never receives your account or content ID or your list of plugins. Internet addresses are only used to stop floods: they
stay in memory and aren't saved.

**Delete my data**, under Settings, removes all of it, along with titles you set for others. CozyTitle then stays disconnected
until you connect again. If someone has blocked you, your character's name stays on their block list. Unanswered requests are
removed after 7 days, and characters and installs after 90 days unused. Daily backups are kept for 7 days, so deleted data can
stay in a backup for up to a week.

The server can't check who really owns a character. The first install to use a name keeps it.

On your own PC, the plugin keeps its secret key, your characters' current titles, and anything it still has to tell the server.
That way your title stays on, and clearing it works, even when the server can't be reached.

## Building

With the .NET 10 SDK and Dalamud installed. These build the plugin, run the checks, and run the server on your own PC:

```powershell
dotnet build CozyTitle/CozyTitle.csproj -c Release
dotnet run --project CozyTitle.Checks
dotnet run --project CozyTitle.Server
```

To try the plugin alone, load it as a dev plugin and run `./playtest.ps1`. It starts the server and a pretend second player you
control by typing. In the plugin's Settings tab, under Development, press "Use the server on this PC".

## License

MIT. See [LICENSE](LICENSE).
