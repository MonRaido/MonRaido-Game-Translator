namespace MonRaido.Core.Models;

public enum GameEngineType
{
    Unknown = 0,
    Unity = 1,
    Unreal = 2
}

public enum UnityBackend
{
    Unknown = 0,
    Mono = 1,
    Il2Cpp = 2
}

public enum CpuArchitecture
{
    Unknown = 0,
    X86 = 1,
    X64 = 2
}

public sealed class GameInfo
{
    public string GameDirectory { get; set; } = string.Empty;
    public string GameName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
    public string? DataDirectory { get; set; }
    public GameEngineType EngineType { get; set; } = GameEngineType.Unknown;
    public string? EngineVersion { get; set; }
    public CpuArchitecture Architecture { get; set; } = CpuArchitecture.Unknown;
    public UnityBackend UnityBackend { get; set; } = UnityBackend.Unknown;
    public bool HasBepInEx { get; set; }
    public bool HasMelonLoader { get; set; }
    public bool HasXUnityAutoTranslator { get; set; }
    public bool HasStreamingAssets { get; set; }
    public bool HasLocalizationBundles { get; set; }
    public bool HasAntiCheat { get; set; }
    public List<string> AntiCheatNames { get; set; } = [];
    public List<string> AssetFiles { get; set; } = [];
    public List<string> TextFileCandidates { get; set; } = [];
    public List<string> Notes { get; set; } = [];
}
