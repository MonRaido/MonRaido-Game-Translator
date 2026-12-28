using MonRaido.Core.Models;

namespace MonRaido.Core.Profiles;

public enum ModProfileMode
{
    RuntimeMod = 0,
    StaticFile = 1
}

public enum ModProfileStatus
{
    Ready = 0,
    Template = 1,
    Planned = 2
}

public sealed class ModProfileMatchRules
{
    public GameEngineType EngineType { get; set; } = GameEngineType.Unity;
    public UnityBackend? UnityBackend { get; set; }
    public CpuArchitecture? Architecture { get; set; }
    public string? UnityVersionPrefix { get; set; }
    public string? RequiresTextExtension { get; set; }
    public string? GameNameContains { get; set; }
}

public sealed class ModProfile
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public ModProfileMode Mode { get; set; } = ModProfileMode.RuntimeMod;
    public ModProfileStatus Status { get; set; } = ModProfileStatus.Template;
    public int Priority { get; set; } = 100;
    public ModProfileMatchRules Match { get; set; } = new();
    public string BepInExTrack { get; set; } = "None";
    public string BepInExDownloadHint { get; set; } = string.Empty;
    public string PayloadFolder { get; set; } = string.Empty;
    public string? RecommendedFontBundle { get; set; }
}

public sealed class ModProfileIndex
{
    public int SchemaVersion { get; set; } = 1;
    public List<ModProfile> Profiles { get; set; } = [];
}
