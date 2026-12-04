#if UNITY_EDITOR
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Unity.SharpZipLib.Utils;
using UnityEditor;
using UnityEngine;

namespace FRFrame.Editor
{
    /// <summary>Reserves a package version and locates completed artifacts for one build target.</summary>
    internal static class FRFramePackageRelease
    {
        internal static string TargetDirectory(string root, BuildTarget target)
        {
            return Path.Combine(root, target.ToString());
        }

        internal static string ArchiveDirectory(string root, string version, bool patch)
        {
            return Path.Combine(root, patch ? "Patch" : "Full", version);
        }

        internal static string ArchivePath(string directory, string fileName)
        {
            if (fileName != Path.GetFileName(fileName) || !fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"输出名称必须是 ZIP 文件名：{fileName}");

            return Path.Combine(directory, fileName);
        }

        internal static string FindArchive(string root, string version, bool patch)
        {
            string directory = ArchiveDirectory(root, version, patch);
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, "*.zip").FirstOrDefault() ?? string.Empty
                : string.Empty;
        }

        internal static void RequireUnbuilt(string root, string version, bool patch)
        {
            string archive = FindArchive(root, version, patch);
            if (!string.IsNullOrEmpty(archive))
                throw new InvalidOperationException($"该平台的 {version} 已构建：{archive}。请直接使用此产物，内容变化时创建新发布。");
        }

        internal static GamePackageVersion FullVersion(string value, bool startNewRelease)
        {
            GamePackageVersion current = GamePackageVersion.Parse(value);
            if (startNewRelease)
                return current.NextFull();

            if (current.patch != 0)
                throw new InvalidOperationException($"当前发布 {current} 是补丁版本，请使用「构建当前补丁发布」。");

            return current;
        }

        internal static GamePackageVersion PatchVersion(string value, bool startNewRelease)
        {
            GamePackageVersion current = GamePackageVersion.Parse(value);
            if (startNewRelease)
                return current.NextPatch();

            if (current.patch == 0)
                throw new InvalidOperationException($"当前发布 {current} 是整包版本，请先创建补丁发布。");

            return current;
        }

        internal static void SaveVersion(UnityEngine.Object profile, string version, BuildTarget target, FRFrameBuildLogger logger)
        {
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);
            logger.Info($"[PackageRelease] 已确定目标版本：{target} / {version}。构建失败时可使用当前版本重试。");
        }

        internal static void RequireTarget(string actualTarget, BuildTarget target, string path)
        {
            if (actualTarget != target.ToString())
                throw new InvalidOperationException($"产物平台不匹配：{path}。需要 {target}，实际为 {(string.IsNullOrEmpty(actualTarget) ? "旧格式（没有平台记录）" : actualTarget)}。");
        }

        internal static bool CanPatchFrom(GamePackageVersion baseline, GamePackageVersion target)
        {
            return baseline.IsSameMajor(target) &&
                (baseline.full < target.full || (baseline.full == target.full && baseline.patch < target.patch));
        }

        internal static string FindPatchBaseline(string root, GamePackageVersion target, string fileManifestName)
        {
            string stage = Path.Combine(root, "Stage");
            if (!Directory.Exists(stage))
                return string.Empty;

            return Directory.EnumerateDirectories(stage)
                .Select(path => (Path: path, Parsed: GamePackageVersion.TryParse(Path.GetFileName(path), out GamePackageVersion version), Version: version))
                .Where(entry => entry.Parsed && CanPatchFrom(entry.Version, target)
                    && File.Exists(entry.Version.patch == 0
                        ? Path.Combine(entry.Path, "build_info.json")
                        : Path.Combine(root, "PatchStage", entry.Version.ToString(), "build_info.json")))
                .Select(entry => (Manifest: Path.Combine(entry.Path, fileManifestName), entry.Version))
                .Where(entry => File.Exists(entry.Manifest))
                .OrderByDescending(entry => entry.Version.full)
                .ThenByDescending(entry => entry.Version.patch)
                .Select(entry => entry.Manifest)
                .FirstOrDefault() ?? string.Empty;
        }

        internal static T ReadArchiveManifest<T>(string path, string manifestName) where T : class
        {
            using ZipArchive archive = ZipFile.OpenRead(path);
            ZipArchiveEntry entry = archive.GetEntry(manifestName);
            if (entry == null)
                return null;

            using StreamReader reader = new StreamReader(entry.Open());
            return JsonUtility.FromJson<T>(reader.ReadToEnd());
        }

        internal static void WriteArchive(string path, string stageRoot)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporaryPath = path + ".tmp";
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);

            // The final ZIP is the completion marker. A failed compression leaves it absent.
            ZipUtility.CompressFolderToZip(temporaryPath, string.Empty, stageRoot);
            File.Move(temporaryPath, path);
        }

        internal static void DeleteOlderFullArchives(string root, string version, FRFrameBuildLogger logger)
        {
            GamePackageVersion current = GamePackageVersion.Parse(version);
            foreach (string directory in Directory.EnumerateDirectories(Path.Combine(root, "Full")))
            {
                if (!GamePackageVersion.TryParse(Path.GetFileName(directory), out GamePackageVersion candidate))
                    continue;

                bool older = candidate.major < current.major || CanPatchFrom(candidate, current);
                if (!older)
                    continue;

                foreach (string path in Directory.EnumerateFiles(directory, "*.zip"))
                {
                    File.Delete(path);
                    logger.Info($"[PackageRelease] History full package deleted: {path}");
                }
            }
        }
    }
}
#endif
