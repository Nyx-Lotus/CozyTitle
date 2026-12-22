# CozyTitle

A Dalamud plugin for FFXIV that lets friends set each other's [Honorific](https://github.com/Caraxi/Honorific) titles.

**In development, not released yet.** Right now it has the title editor and its preview. Sending titles comes next.

## What it will do

- You ask another CozyTitle user for permission. They approve you once, and can take it back or block you at any time.
- You design a title, see how it looks in the window, and send it.
- It stays on until they clear it. Clearing brings back their own Honorific title.

## What it needs

The Honorific plugin, which is what shows the titles. CozyTitle isn't made by or affiliated with Honorific's author.

Making gradient titles is a perk for Honorific's supporters, so CozyTitle asks about that before offering gradients, like
Honorific does. You can support its author on [Ko-fi](https://ko-fi.com/Caraxi).

## Building

With the .NET 10 SDK and Dalamud installed:

```powershell
dotnet build CozyTitle/CozyTitle.csproj -c Release
dotnet run --project CozyTitle.Checks
```

## License

MIT. See [LICENSE](LICENSE).
