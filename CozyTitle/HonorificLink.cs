using System.Numerics;
using CozyTitle.Core;
using Dalamud.Plugin.Ipc;
using Newtonsoft.Json;

namespace CozyTitle;

public enum HonorificState { Missing, WrongVersion, Ready }

/// <summary>
/// The only place that talks to Honorific. Dalamud plugins can offer named functions to each other ("IPC"); these are
/// Honorific's. Everything here must run on the game's main thread, which window drawing, commands and unloading do.
/// CozyTitle only ever touches your own character, which is always number 0 in the game's list of characters.
/// </summary>
public sealed class HonorificLink : IDisposable
{
    private const int Me = 0;
    private const uint NeededMajorVersion = 3;

    private readonly ICallGateSubscriber<(uint, uint)> apiVersion;
    private readonly ICallGateSubscriber<int, string, object> setTitle;
    private readonly ICallGateSubscriber<int, object> clearTitle;
    private readonly ICallGateSubscriber<string> getLocalTitle;
    private readonly ICallGateSubscriber<object> ready, disposing;
    private long nextCheck;

    public HonorificLink()
    {
        var pi = Plugin.PluginInterface;
        apiVersion = pi.GetIpcSubscriber<(uint, uint)>("Honorific.ApiVersion");
        setTitle = pi.GetIpcSubscriber<int, string, object>("Honorific.SetCharacterTitle");
        clearTitle = pi.GetIpcSubscriber<int, object>("Honorific.ClearCharacterTitle");
        getLocalTitle = pi.GetIpcSubscriber<string>("Honorific.GetLocalCharacterTitle");
        ready = pi.GetIpcSubscriber<object>("Honorific.Ready");
        disposing = pi.GetIpcSubscriber<object>("Honorific.Disposing");
        ready.Subscribe(OnRestarted);
        disposing.Subscribe(OnRestarted);
    }

    /// <summary>Honorific started or stopped. Either way, the title we gave it is gone.</summary>
    public event Action? Restarted;

    private void OnRestarted()
    {
        Applied = null;
        nextCheck = 0;
        Restarted?.Invoke();
    }

    /// <summary>The title we last put on this character, or null.</summary>
    public TitleDesign? Applied { get; private set; }

    /// <summary>Whether Honorific is there and speaks the version we need. Looked up at most once a second.</summary>
    public HonorificState State
    {
        get
        {
            if (Environment.TickCount64 < nextCheck) return field;
            nextCheck = Environment.TickCount64 + 1000;
            try { field = apiVersion.InvokeFunc().Item1 == NeededMajorVersion ? HonorificState.Ready : HonorificState.WrongVersion; }
            catch (Exception) { field = HonorificState.Missing; } // calling a function nobody offers throws
            return field;
        }
    }

    /// <summary>Puts a title on your character. Returns what went wrong, or null when Honorific is showing it.</summary>
    public string? Apply(TitleDesign title)
    {
        if (State != HonorificState.Ready) return "Honorific isn't available.";
        if (Plugin.Objects.LocalPlayer == null) return "Log in to a character first.";
        try
        {
            setTitle.InvokeAction(Me, JsonConvert.SerializeObject(HonorificTitle.From(title)));
            Applied = title;
            // Honorific keeps quiet when it can't use a title, so ask it what it's showing now.
            return IsShowing(title) ? null : "Honorific didn't show the title.";
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Setting the title through Honorific failed");
            return "Honorific couldn't set the title.";
        }
    }

    /// <summary>
    /// Takes our title off, which brings back the user's own Honorific title. If something else has replaced ours since, that
    /// is left alone, because Honorific's clear removes whatever another plugin set.
    /// </summary>
    public void Clear()
    {
        if (Applied is not { } ours || Plugin.Objects.LocalPlayer == null) return;
        try
        {
            if (IsShowing(ours)) clearTitle.InvokeAction(Me);
        }
        catch (Exception ex) { Plugin.Log.Debug(ex, "Clearing the title failed (Honorific may be unloaded, which clears it too)"); }
        Applied = null;
    }

    /// <summary>The character logged out, which makes Honorific drop the title by itself. The next character starts without one.</summary>
    public void LoggedOut() => Applied = null;

    /// <summary>
    /// Whether Honorific is showing exactly this title on your character. If so, it counts as ours from then on, even if we
    /// lost track of having set it. Otherwise nothing would take it off later.
    /// </summary>
    public bool IsShowing(TitleDesign title)
    {
        try
        {
            if (JsonConvert.DeserializeObject<HonorificTitle>(getLocalTitle.InvokeFunc()) is not { } now || !now.Matches(HonorificTitle.From(title))) return false;
            Applied = title;
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Debug(ex, "Asking Honorific for the current title failed");
            return false;
        }
    }

    public void Dispose()
    {
        ready.Unsubscribe(OnRestarted);
        disposing.Unsubscribe(OnRestarted);
        Clear();
    }

    /// <summary>A title in Honorific's own format. It finds the values by name, so these names have to match its names exactly.</summary>
    private sealed class HonorificTitle
    {
        public string? Title;
        public bool IsPrefix;
        public bool IsOriginal;
        public Vector3? Color;
        public Vector3? Glow;
        public Vector3? Color3;
        public int? GradientColourSet;
        public int? GradientAnimationStyle;

        public static HonorificTitle From(TitleDesign t) => new()
        {
            Title = t.Text, IsPrefix = t.AboveName, IsOriginal = false,
            Color = Vector(t.Color), Glow = Vector(t.Glow), Color3 = Vector(t.GradientEnd),
            GradientColourSet = t.Gradient, GradientAnimationStyle = (int?)t.Animation,
        };

        public bool Matches(HonorificTitle o) => Title == o.Title && IsPrefix == o.IsPrefix && IsOriginal == o.IsOriginal
            && Near(Color, o.Color) && Near(Glow, o.Glow) && Near(Color3, o.Color3)
            && GradientColourSet == o.GradientColourSet && GradientAnimationStyle == o.GradientAnimationStyle;

        private static Vector3? Vector(Rgb? c) => c is { } x ? new Vector3(x.R, x.G, x.B) : null;
        // Numbers can change in the last decimal on their way through text, so compare with a little slack.
        private static bool Near(Vector3? a, Vector3? b) => a is { } x && b is { } y ? Vector3.Distance(x, y) < 0.001f : a.HasValue == b.HasValue;
    }
}
