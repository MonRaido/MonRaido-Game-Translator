using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MonRaido.Core.Profiles;

public static class ModProfileCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    public static (string RootDirectory, ModProfileIndex Index) Load(string profilesDirectory)
    {
        var fullRoot = Path.GetFullPath(profilesDirectory);
        var indexPath = Path.Combine(fullRoot, "index.json");
        if (!File.Exists(indexPath))
        {
            throw new FileNotFoundException($"Mod profile index not found: {indexPath}");
        }

        var json = File.ReadAllText(indexPath, Encoding.UTF8);
        var index = JsonSerializer.Deserialize<ModProfileIndex>(json, JsonOptions)
                    ?? throw new InvalidDataException($"Could not parse profile index: {indexPath}");

        return (fullRoot, index);
    }

    public static string FindDefaultProfilesDirectory(string? startDirectory = null)
    {
        var dir = new DirectoryInfo(Path.GetFullPath(startDirectory ?? AppContext.BaseDirectory));
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "mod-profiles");
            if (File.Exists(Path.Combine(candidate, "index.json")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return Path.Combine(Directory.GetCurrentDirectory(), "mod-profiles");
    }

    public static bool HasPayloadFiles(string profilesRoot, ModProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.PayloadFolder))
        {
            return false;
        }

        var payloadPath = Path.Combine(profilesRoot, profile.PayloadFolder.Replace('/', Path.DirectorySeparatorChar));
        return Directory.Exists(payloadPath) &&
               Directory.EnumerateFiles(payloadPath, "*", SearchOption.AllDirectories).Any();
    }
}
