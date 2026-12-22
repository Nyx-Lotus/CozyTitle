using Dalamud.Configuration;

namespace CozyTitle;

/// <summary>Settings Dalamud saves for us between sessions.</summary>
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    /// <summary>The user ticked the box saying they support Honorific, which is what its author asks before offering gradients.</summary>
    public bool OfferGradients { get; set; }
    public bool LightPreview { get; set; }

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}
