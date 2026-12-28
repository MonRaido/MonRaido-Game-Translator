using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Unity.AssetBundles;

public sealed record BundleObjectSummary(
    string BundleFile,
    string AssetsFileName,
    string UnityVersion,
    bool TypeTreeEnabled,
    int MonoBehaviourCount,
    int TextAssetCount,
    int StringTableCount,
    int StringEntryCount);

/// <summary>
/// Reads and patches Unity Addressables Localization StringTable bundles
/// (localization-string-tables-*.bundle) and TextAsset objects inside UnityFS
/// bundles using AssetsTools.NET. Works identically for Mono and IL2CPP games.
/// </summary>
public sealed class UnityLocalizationBundleExtractor
{
    public BundleObjectSummary InspectBundle(string bundlePath)
    {
        var manager = new AssetsManager();
        try
        {
            var bunInst = manager.LoadBundleFile(bundlePath, true);
            var assetsFileName = FindFirstSerializedFileName(bunInst.file);
            if (assetsFileName is null)
            {
                return new BundleObjectSummary(Path.GetFileName(bundlePath), string.Empty, string.Empty, false, 0, 0, 0, 0);
            }

            var afileInst = manager.LoadAssetsFileFromBundle(bunInst, assetsFileName, loadDeps: false);
            var afile = afileInst.file;
            var monoCount = 0;
            var textCount = 0;
            var tableCount = 0;
            var stringCount = 0;

            foreach (var info in afile.AssetInfos)
            {
                if (info.TypeId == (int)AssetClassID.TextAsset)
                {
                    textCount++;
                    continue;
                }

                if (info.TypeId != (int)AssetClassID.MonoBehaviour)
                {
                    continue;
                }

                monoCount++;
                var baseField = TryGetBaseField(manager, afileInst, info);
                if (baseField is null || !IsStringTableField(baseField, out var tableArray))
                {
                    continue;
                }

                tableCount++;
                stringCount += tableArray!.Children.Count;
            }

            return new BundleObjectSummary(
                Path.GetFileName(bundlePath),
                assetsFileName,
                afile.Metadata.UnityVersion ?? string.Empty,
                afile.Metadata.TypeTreeEnabled,
                monoCount,
                textCount,
                tableCount,
                stringCount);
        }
        finally
        {
            manager.UnloadAll();
        }
    }

    public IReadOnlyList<TranslationEntry> ExtractFromBundle(string gameDirectory, string bundlePath)
    {
        var manager = new AssetsManager();
        try
        {
            var bunInst = manager.LoadBundleFile(bundlePath, true);
            var relativePath = Path.GetRelativePath(gameDirectory, bundlePath).Replace('\\', '/');
            var entries = new List<TranslationEntry>();

            foreach (var dirInfo in bunInst.file.BlockAndDirInfo.DirectoryInfos)
            {
                if (dirInfo.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    dirInfo.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AssetsFileInstance afileInst;
                try
                {
                    afileInst = manager.LoadAssetsFileFromBundle(bunInst, dirInfo.Name, loadDeps: false);
                }
                catch
                {
                    continue;
                }

                foreach (var info in afileInst.file.AssetInfos)
                {
                    if (info.TypeId == (int)AssetClassID.MonoBehaviour)
                    {
                        ExtractStringTable(manager, afileInst, info, dirInfo.Name, relativePath, entries);
                    }
                    else if (info.TypeId == (int)AssetClassID.TextAsset)
                    {
                        ExtractTextAsset(manager, afileInst, info, dirInfo.Name, relativePath, entries);
                    }
                }
            }

            return entries;
        }
        finally
        {
            manager.UnloadAll();
        }
    }

    /// <summary>
    /// Applies translated StringTable / TextAsset values back into a UnityFS bundle
    /// and writes the repacked bundle (LZ4 compressed) to <paramref name="outputBundlePath"/>.
    /// </summary>
    public int ApplyToBundle(
        string sourceBundlePath,
        string outputBundlePath,
        IReadOnlyDictionary<string, string> translationsByKey,
        bool compressLz4 = true)
    {
        var manager = new AssetsManager();
        try
        {
            var bunInst = manager.LoadBundleFile(sourceBundlePath, true);
            var bun = bunInst.file;
            var totalApplied = 0;
            var anyModified = false;

            for (var i = 0; i < bun.BlockAndDirInfo.DirectoryInfos.Count; i++)
            {
                var dirInfo = bun.BlockAndDirInfo.DirectoryInfos[i];
                if (dirInfo.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) ||
                    dirInfo.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                AssetsFileInstance afileInst;
                try
                {
                    afileInst = manager.LoadAssetsFileFromBundle(bunInst, dirInfo.Name, loadDeps: false);
                }
                catch
                {
                    continue;
                }

                var fileModified = false;

                foreach (var info in afileInst.file.AssetInfos)
                {
                    if (info.TypeId == (int)AssetClassID.MonoBehaviour)
                    {
                        var baseField = TryGetBaseField(manager, afileInst, info);
                        if (baseField is null || !IsStringTableField(baseField, out var tableArray))
                        {
                            continue;
                        }

                        var tableName = baseField["m_Name"].AsString;
                        var changed = false;

                        foreach (var item in tableArray!.Children)
                        {
                            var mId = item["m_Id"].AsLong;
                            var key = $"table:{tableName}::{mId}";
                            if (!translationsByKey.TryGetValue(key, out var translated))
                            {
                                continue;
                            }

                            item["m_Localized"].AsString = translated;
                            changed = true;
                            totalApplied++;
                        }

                        if (changed)
                        {
                            info.SetNewData(baseField);
                            fileModified = true;
                        }
                    }
                    else if (info.TypeId == (int)AssetClassID.TextAsset)
                    {
                        var baseField = TryGetBaseField(manager, afileInst, info);
                        if (baseField is null)
                        {
                            continue;
                        }

                        var name = baseField["m_Name"].AsString;
                        var key = $"textasset:{name}::{info.PathId}";
                        if (!translationsByKey.TryGetValue(key, out var translated))
                        {
                            continue;
                        }

                        baseField["m_Script"].AsString = translated;
                        info.SetNewData(baseField);
                        fileModified = true;
                        totalApplied++;
                    }
                }

                if (fileModified)
                {
                    dirInfo.SetNewData(afileInst.file);
                    anyModified = true;
                }
            }

            if (!anyModified)
            {
                return 0;
            }

            var outFull = Path.GetFullPath(outputBundlePath);
            var outDir = Path.GetDirectoryName(outFull);
            if (!string.IsNullOrEmpty(outDir))
            {
                Directory.CreateDirectory(outDir);
            }

            var tempPath = outFull + ".monraido.tmp";
            var uncompressedPath = outFull + ".monraido.uncomp.tmp";

            try
            {
                if (compressLz4)
                {
                    using (var uncompWriter = new AssetsFileWriter(uncompressedPath))
                    {
                        bun.Write(uncompWriter);
                    }

                    var newBun = new AssetBundleFile();
                    using (var uncompReader = new AssetsFileReader(uncompressedPath))
                    using (var compWriter = new AssetsFileWriter(tempPath))
                    {
                        newBun.Read(uncompReader);
                        newBun.Pack(compWriter, AssetBundleCompressionType.LZ4);
                    }
                    newBun.Close();
                }
                else
                {
                    using var writer = new AssetsFileWriter(tempPath);
                    bun.Write(writer);
                }

                bun.Close();
                manager.UnloadAll();

                File.Move(tempPath, outFull, overwrite: true);
            }
            finally
            {
                if (File.Exists(uncompressedPath)) File.Delete(uncompressedPath);
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }

            return totalApplied;
        }
        finally
        {
            manager.UnloadAll();
        }
    }

    private static void ExtractStringTable(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        AssetFileInfo info,
        string assetsFileName,
        string relativeBundlePath,
        List<TranslationEntry> entries)
    {
        var baseField = TryGetBaseField(manager, afileInst, info);
        if (baseField is null || !IsStringTableField(baseField, out var tableArray))
        {
            return;
        }

        var tableName = baseField["m_Name"].AsString;
        foreach (var item in tableArray!.Children)
        {
            var mId = item["m_Id"].AsLong;
            var localized = item["m_Localized"].AsString;
            if (string.IsNullOrWhiteSpace(localized))
            {
                continue;
            }

            var key = $"table:{tableName}::{mId}";
            entries.Add(new TranslationEntry
            {
                Id = TextHasher.CreateEntryId(relativeBundlePath, key),
                Key = key,
                SourceFile = relativeBundlePath,
                SourceText = localized,
                SourceHash = TextHasher.ComputeSha256Hex(localized),
                Context = $"{assetsFileName} | StringTable: {tableName}",
                Status = TranslationStatus.Untranslated
            });
        }
    }

    private static void ExtractTextAsset(
        AssetsManager manager,
        AssetsFileInstance afileInst,
        AssetFileInfo info,
        string assetsFileName,
        string relativeBundlePath,
        List<TranslationEntry> entries)
    {
        var baseField = TryGetBaseField(manager, afileInst, info);
        if (baseField is null)
        {
            return;
        }

        var name = baseField["m_Name"].AsString;
        var script = baseField["m_Script"].AsString;
        if (string.IsNullOrWhiteSpace(script) || !script.Any(char.IsLetter))
        {
            return;
        }

        var key = $"textasset:{name}::{info.PathId}";
        entries.Add(new TranslationEntry
        {
            Id = TextHasher.CreateEntryId(relativeBundlePath, key),
            Key = key,
            SourceFile = relativeBundlePath,
            SourceText = script,
            SourceHash = TextHasher.ComputeSha256Hex(script),
            Context = $"{assetsFileName} | TextAsset: {name}",
            Status = TranslationStatus.Untranslated
        });
    }

    private static AssetTypeValueField? TryGetBaseField(AssetsManager manager, AssetsFileInstance afileInst, AssetFileInfo info)
    {
        try
        {
            return manager.GetBaseField(afileInst, info);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[BundleWarn] PathId={info.PathId} TypeId={info.TypeId}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static bool IsStringTableField(AssetTypeValueField baseField, out AssetTypeValueField? tableArray)
    {
        tableArray = null;
        var tableData = baseField["m_TableData"];
        if (tableData.IsDummy)
        {
            return false;
        }

        var array = tableData["Array"];
        if (array.IsDummy)
        {
            return false;
        }

        if (array.Children.Count > 0)
        {
            var first = array.Children[0];
            if (first["m_Id"].IsDummy || first["m_Localized"].IsDummy)
            {
                return false;
            }
        }

        tableArray = array;
        return true;
    }

    private static string? FindFirstSerializedFileName(AssetBundleFile bun)
    {
        foreach (var dirInfo in bun.BlockAndDirInfo.DirectoryInfos)
        {
            if (!dirInfo.Name.EndsWith(".resS", StringComparison.OrdinalIgnoreCase) &&
                !dirInfo.Name.EndsWith(".resource", StringComparison.OrdinalIgnoreCase))
            {
                return dirInfo.Name;
            }
        }

        return null;
    }
}
