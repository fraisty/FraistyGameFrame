#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace FRFrame.Editor
{
    public static class MainPackageBuildUtility
    {
        public const string MainManifestFileName = "main_manifest.json";
        public const string FileManifestFileName = "file_manifest.json";
        public const string PatchManifestFileName = "main_patch_manifest.json";
        public const string PublishManifestFileName = "publish_manifest.json";

        public static string BuildPublishPackage(FRFrameBuildContext context)
        {
            FRFrameBuildProfile profile = RequireBuildProfile(context);
            string version = GamePackageVersion.Parse(profile.packageVersion).ToString();
            string mainZipPath = profile.publishMainPackageZipPath;
            if (string.IsNullOrEmpty(mainZipPath))
                throw new InvalidOperationException("发布聚合包需要先选择当前平台的主包 ZIP。");

            var mainManifest = FRFramePackageRelease.ReadArchiveManifest<MainPackageBuildManifest>(mainZipPath, MainManifestFileName);
            var mainPatchManifest = mainManifest == null
                ? FRFramePackageRelease.ReadArchiveManifest<MainPatchBuildManifest>(mainZipPath, PatchManifestFileName)
                : null;
            FRFramePackageRelease.RequireTarget(mainManifest?.buildTarget ?? mainPatchManifest?.buildTarget, context.BuildTarget, mainZipPath);
            if ((mainManifest?.version ?? mainPatchManifest?.toVersion) != version)
                throw new InvalidOperationException($"请选择当前主包发布 {version} 的 ZIP：{mainZipPath}");

            string outputDirectory = GetPublishOutputDirectory(context);
            string publishBuild = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string zipPath = FRFramePackageRelease.ArchivePath(Path.Combine(outputDirectory, version, publishBuild),
                profile.publishPackageNamePattern.Replace("{Version}", version));
            string stageRoot = Path.Combine(outputDirectory, "Stage", version);
            RecreateDirectory(stageRoot);

            string mainZipName = Path.GetFileName(mainZipPath);
            string mainZipStagePath = Path.Combine(stageRoot, "MainPackage", mainZipName);
            Directory.CreateDirectory(Path.GetDirectoryName(mainZipStagePath));
            File.Copy(mainZipPath, mainZipStagePath);

            PublishPackageBuildManifest manifest = new PublishPackageBuildManifest
            {
                buildTarget = context.BuildTarget.ToString(),
                version = version,
                buildTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                mainPackageZip = $"MainPackage/{mainZipName}"
            };

            string gamesRoot = Path.Combine(stageRoot, "Games");
            Directory.CreateDirectory(gamesRoot);
            foreach (string gameZipPath in (profile.publishGamePackageZipPaths ?? Enumerable.Empty<string>()).Where(path => !string.IsNullOrEmpty(path)))
            {
                var gameManifest = FRFramePackageRelease.ReadArchiveManifest<GamePackageBuildManifest>(gameZipPath, GamePackageBuildUtility.GameManifestFileName);
                var gamePatchManifest = gameManifest == null
                    ? FRFramePackageRelease.ReadArchiveManifest<GamePatchBuildManifest>(gameZipPath, GamePackageBuildUtility.PatchManifestFileName)
                    : null;
                FRFramePackageRelease.RequireTarget(gameManifest?.buildTarget ?? gamePatchManifest?.buildTarget, context.BuildTarget, gameZipPath);

                string gameZipName = Path.GetFileName(gameZipPath);
                File.Copy(gameZipPath, Path.Combine(gamesRoot, gameZipName));
                manifest.gamePackageZips.Add($"Games/{gameZipName}");
            }

            WriteJson(Path.Combine(stageRoot, PublishManifestFileName), manifest);
            FRFramePackageRelease.WriteArchive(zipPath, stageRoot);
            context.Logger.Info($"[PublishPackage] Output: {zipPath}");
            AssetDatabase.Refresh();
            return zipPath;
        }

        public static string FindLatestMainPackageZip(FRFrameBuildContext context)
        {
            GamePackageVersion version = GamePackageVersion.Parse(RequireBuildProfile(context).packageVersion);
            return FRFramePackageRelease.FindArchive(GetMainOutputDirectory(context), version.ToString(), version.patch != 0);
        }

        public static List<string> FindLatestGamePackageZips(FRFrameBuildContext context)
        {
            List<string> result = new List<string>();
            foreach (GameBuildProfile gameProfile in RequireBuildProfile(context).selectedGameProfiles ?? Enumerable.Empty<GameBuildProfile>())
            {
                if (gameProfile == null)
                    continue;

                GamePackageVersion version = GamePackageVersion.Parse(gameProfile.packageVersion);
                string root = GamePackageBuildUtility.GetGameOutputDirectory(context, gameProfile);
                string zipPath = FRFramePackageRelease.FindArchive(root, version.ToString(), version.patch != 0);
                if (!string.IsNullOrEmpty(zipPath))
                    result.Add(zipPath);
                else
                    context.Logger.Warning($"[PublishPackage] {context.BuildTarget} 尚无 {gameProfile.gameId} 当前版本 {version} 的 ZIP，未自动选入。");
            }

            return result;
        }

        internal static void PrepareFullRelease(FRFrameBuildContext context, bool startNewRelease)
        {
            FRFrameBuildProfile profile = RequireBuildProfile(context);
            string version = FRFramePackageRelease.FullVersion(profile.packageVersion, startNewRelease).ToString();
            FRFramePackageRelease.RequireUnbuilt(GetMainOutputDirectory(context), version, false);
            if (startNewRelease)
            {
                profile.packageVersion = version;
                FRFramePackageRelease.SaveVersion(profile, version, context.BuildTarget, context.Logger);
            }
        }

        public static string BuildFullPackage(FRFrameBuildContext context)
        {
            return BuildFullPackage(context, startNewRelease: true);
        }

        public static string BuildFullPackage(FRFrameBuildContext context, bool startNewRelease)
        {
            PrepareFullRelease(context, startNewRelease);
            BootstrapConfigExporter.Export(context);
            return BuildPreparedFullPackage(context);
        }

        internal static string BuildPreparedFullPackage(FRFrameBuildContext context)
        {
            FRFrameBuildProfile profile = context.BuildProfile;
            string version = profile.packageVersion;
            string stageRoot = GetStageRoot(context, version);
            RecreateDirectory(stageRoot);
            BuildStage(context, stageRoot);

            MainPackageBuildManifest manifest = CreateMainManifest(context);
            manifest.files = CreateFileManifest(stageRoot);
            WriteJson(Path.Combine(stageRoot, MainManifestFileName), manifest);
            WriteJson(Path.Combine(stageRoot, FileManifestFileName), new MainPackageFileManifest { files = manifest.files });

            string outputDirectory = GetMainOutputDirectory(context);
            string zipPath = FRFramePackageRelease.ArchivePath(FRFramePackageRelease.ArchiveDirectory(outputDirectory, version, false), ResolveMainFullPackageName(profile));
            FRFramePackageRelease.WriteArchive(zipPath, stageRoot);
            WriteFullPackageRecord(context, stageRoot, zipPath, manifest.files.Count);
            if (profile.clearHistoryMainFullPackages)
                FRFramePackageRelease.DeleteOlderFullArchives(outputDirectory, version, context.Logger);

            context.Logger.Info($"[MainFullPackage] Output: {zipPath}");
            AssetDatabase.Refresh();
            return zipPath;
        }

        public static string BuildPatchPackage(FRFrameBuildContext context, string oldFileManifestPath, bool startNewRelease = true)
        {
            var baseline = PreparePatchRelease(context, oldFileManifestPath, startNewRelease);
            return BuildPreparedPatchPackage(context, baseline);
        }

        internal static (string Path, string Version, MainPackageFileManifest Files) PreparePatchRelease(
            FRFrameBuildContext context, string oldFileManifestPath, bool startNewRelease)
        {
            FRFrameBuildProfile profile = RequireBuildProfile(context);
            GamePackageVersion targetVersion = FRFramePackageRelease.PatchVersion(profile.packageVersion, startNewRelease);
            string outputDirectory = GetMainOutputDirectory(context);
            FRFramePackageRelease.RequireUnbuilt(outputDirectory, targetVersion.ToString(), true);
            if (string.IsNullOrEmpty(oldFileManifestPath))
                oldFileManifestPath = FRFramePackageRelease.FindPatchBaseline(outputDirectory, targetVersion, FileManifestFileName);
            if (!File.Exists(oldFileManifestPath))
                throw new FileNotFoundException($"未找到 {context.BuildTarget} 的旧主包清单。请先构建该平台整包，或选择同平台的旧清单。", oldFileManifestPath);

            string summaryPath = Path.Combine(Path.GetDirectoryName(oldFileManifestPath), MainManifestFileName);
            var baseline = JsonUtility.FromJson<MainPackageBuildManifest>(File.ReadAllText(summaryPath));
            FRFramePackageRelease.RequireTarget(baseline?.buildTarget, context.BuildTarget, summaryPath);
            string fromVersion = baseline.version;
            if (!FRFramePackageRelease.CanPatchFrom(GamePackageVersion.Parse(fromVersion), targetVersion))
                throw new InvalidOperationException($"主包补丁要求同一大版本且来源早于目标：{fromVersion} → {targetVersion}。");

            var oldManifest = JsonUtility.FromJson<MainPackageFileManifest>(File.ReadAllText(oldFileManifestPath));
            if (oldManifest?.files == null)
                throw new InvalidDataException($"主包旧文件清单无效：{oldFileManifestPath}");

            if (startNewRelease)
            {
                profile.packageVersion = targetVersion.ToString();
                FRFramePackageRelease.SaveVersion(profile, profile.packageVersion, context.BuildTarget, context.Logger);
            }

            return (oldFileManifestPath, fromVersion, oldManifest);
        }

        internal static string BuildPreparedPatchPackage(FRFrameBuildContext context,
            (string Path, string Version, MainPackageFileManifest Files) baseline)
        {
            FRFrameBuildProfile profile = context.BuildProfile;
            string fromVersion = baseline.Version;
            BootstrapConfigExporter.Export(context);
            string fullStageRoot = GetStageRoot(context, profile.packageVersion);
            RecreateDirectory(fullStageRoot);
            BuildStage(context, fullStageRoot);

            MainPackageBuildManifest manifest = CreateMainManifest(context);
            manifest.files = CreateFileManifest(fullStageRoot);
            WriteJson(Path.Combine(fullStageRoot, MainManifestFileName), manifest);
            WriteJson(Path.Combine(fullStageRoot, FileManifestFileName), new MainPackageFileManifest { files = manifest.files });

            List<MainPackageFileRecord> oldFiles = baseline.Files.files;
            List<MainPackageFileRecord> newFiles = CreateFileManifest(fullStageRoot);
            Dictionary<string, MainPackageFileRecord> oldFileMap = oldFiles.ToDictionary(file => file.path);
            Dictionary<string, MainPackageFileRecord> newFileMap = newFiles.ToDictionary(file => file.path);
            List<MainPackageFileRecord> changedFiles = newFiles
                .Where(file => !oldFileMap.TryGetValue(file.path, out MainPackageFileRecord oldFile) || oldFile.hash != file.hash || oldFile.size != file.size)
                .ToList();
            List<string> deletedFiles = oldFileMap.Keys.Where(path => !newFileMap.ContainsKey(path)).OrderBy(path => path).ToList();

            string patchRoot = GetPatchStageRoot(context, profile.packageVersion);
            RecreateDirectory(patchRoot);
            foreach (MainPackageFileRecord file in changedFiles)
            {
                string source = Path.Combine(fullStageRoot, file.path);
                string destination = Path.Combine(patchRoot, file.path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(source, destination, true);
            }

            MainPatchBuildManifest patchManifest = new MainPatchBuildManifest
            {
                buildTarget = context.BuildTarget.ToString(),
                fromVersion = fromVersion,
                toVersion = profile.packageVersion,
                buildTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                changedFiles = changedFiles,
                deletedFiles = deletedFiles
            };
            WriteJson(Path.Combine(patchRoot, PatchManifestFileName), patchManifest);

            string zipPath = FRFramePackageRelease.ArchivePath(FRFramePackageRelease.ArchiveDirectory(GetMainOutputDirectory(context), profile.packageVersion, true), ResolveMainPatchPackageName(profile, fromVersion));
            FRFramePackageRelease.WriteArchive(zipPath, patchRoot);
            WritePatchPackageRecord(context, patchRoot, zipPath, baseline.Path, patchManifest, newFiles.Count);
            context.Logger.Info($"[MainPatchPackage] Output: {zipPath}");
            AssetDatabase.Refresh();
            return zipPath;
        }

        public static string FindDefaultOldFileManifest(FRFrameBuildContext context, bool startNewRelease = true)
        {
            GamePackageVersion target = FRFramePackageRelease.PatchVersion(RequireBuildProfile(context).packageVersion, startNewRelease);
            return FRFramePackageRelease.FindPatchBaseline(GetMainOutputDirectory(context), target, FileManifestFileName);
        }

        public static string GetStageRoot(FRFrameBuildContext context, string version)
        {
            return Path.Combine(GetMainOutputDirectory(context), "Stage", version);
        }

        private static void BuildStage(FRFrameBuildContext context, string stageRoot)
        {
            CopyDirectory("Assets/StreamingAssets/HotFix", Path.Combine(stageRoot, "HotFix"), context.Logger, true);
            CopyDirectory(Path.Combine(Application.streamingAssetsPath, BootstrapFileNames.DirectoryName), Path.Combine(stageRoot, BootstrapFileNames.DirectoryName), context.Logger, false);
        }

        private static MainPackageBuildManifest CreateMainManifest(FRFrameBuildContext context)
        {
            return new MainPackageBuildManifest
            {
                buildTarget = context.BuildTarget.ToString(),
                version = context.BuildProfile.packageVersion,
                buildTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
        }

        private static List<MainPackageFileRecord> CreateFileManifest(string root)
        {
            return Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                .Where(path => Path.GetFileName(path) != FileManifestFileName && !IsMetaFile(path))
                .Select(path => new MainPackageFileRecord
                {
                    path = ToRelativePath(root, path),
                    hash = ComputeHash(path),
                    size = new FileInfo(path).Length
                })
                .OrderBy(file => file.path)
                .ToList();
        }

        private static string ComputeHash(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty).ToLowerInvariant();
            }
        }

        private static string ToRelativePath(string root, string path)
        {
            Uri rootUri = new Uri(AppendDirectorySeparatorChar(Path.GetFullPath(root)));
            Uri fileUri = new Uri(Path.GetFullPath(path));
            return Uri.UnescapeDataString(rootUri.MakeRelativeUri(fileUri).ToString()).Replace('/', Path.DirectorySeparatorChar).Replace('\\', '/');
        }

        private static string AppendDirectorySeparatorChar(string path)
        {
            return path.EndsWith(Path.DirectorySeparatorChar.ToString()) ? path : path + Path.DirectorySeparatorChar;
        }

        private static bool IsMetaFile(string path)
        {
            return Path.GetExtension(path).Equals(".meta", StringComparison.OrdinalIgnoreCase);
        }

        private static void CopyDirectory(string source, string destination, FRFrameBuildLogger logger, bool required)
        {
            if (!Directory.Exists(source))
            {
                if (required)
                {
                    throw new DirectoryNotFoundException(source);
                }

                logger.Warning($"[MainPackage] 目录不存在，跳过：{source}");
                return;
            }

            Directory.CreateDirectory(destination);
            foreach (string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(directory.Replace(source, destination));
            }

            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                if (IsMetaFile(file))
                {
                    continue;
                }

                string destinationFile = file.Replace(source, destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destinationFile));
                File.Copy(file, destinationFile, true);
            }

            logger.Info($"[MainPackage] 目录已复制：{source} -> {destination}");
        }

        private static void RecreateDirectory(string path)
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }

            Directory.CreateDirectory(path);
        }

        private static void WriteJson(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonUtility.ToJson(value, true));
        }

        private static void WriteFullPackageRecord(FRFrameBuildContext context, string stageRoot, string zipPath, int fileCount)
        {
            MainPackageBuildRecord record = CreateBaseRecord(context.BuildProfile, "Full", stageRoot, zipPath);
            record.version = context.BuildProfile.packageVersion;
            record.toVersion = context.BuildProfile.packageVersion;
            record.totalFileCount = fileCount;
            WriteBuildRecord(context, record);
            WriteJson(Path.Combine(stageRoot, "build_info.json"), record);
        }

        private static void WritePatchPackageRecord(FRFrameBuildContext context, string patchRoot, string zipPath, string oldFileManifestPath, MainPatchBuildManifest patchManifest, int totalFileCount)
        {
            MainPackageBuildRecord record = CreateBaseRecord(context.BuildProfile, "Patch", patchRoot, zipPath);
            record.version = context.BuildProfile.packageVersion;
            record.fromVersion = patchManifest.fromVersion;
            record.toVersion = patchManifest.toVersion;
            record.oldFileManifestPath = oldFileManifestPath;
            record.totalFileCount = totalFileCount;
            record.changedFileCount = patchManifest.changedFiles.Count;
            record.deletedFileCount = patchManifest.deletedFiles.Count;
            WriteBuildRecord(context, record);
            WriteJson(Path.Combine(patchRoot, "build_info.json"), record);
        }

        private static MainPackageBuildRecord CreateBaseRecord(FRFrameBuildProfile profile, string buildType, string stageRoot, string zipPath)
        {
            return new MainPackageBuildRecord
            {
                buildType = buildType,
                buildTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                zipPath = zipPath,
                stageRoot = stageRoot,
                version = profile.packageVersion
            };
        }

        private static void WriteBuildRecord(FRFrameBuildContext context, MainPackageBuildRecord record)
        {
            string historyPath = Path.Combine(GetMainOutputDirectory(context), "build_history.json");
            MainPackageBuildHistory history = File.Exists(historyPath)
                ? JsonUtility.FromJson<MainPackageBuildHistory>(File.ReadAllText(historyPath))
                : new MainPackageBuildHistory();
            history ??= new MainPackageBuildHistory();
            history.records ??= new List<MainPackageBuildRecord>();
            history.records.Add(record);
            WriteJson(historyPath, history);
        }

        internal static string GetMainOutputDirectory(FRFrameBuildContext context)
        {
            return Path.Combine(FRFramePackageRelease.TargetDirectory(context.OutputRoot, context.BuildTarget), "MainPackage");
        }

        private static string GetPatchStageRoot(FRFrameBuildContext context, string version)
        {
            return Path.Combine(GetMainOutputDirectory(context), "PatchStage", version);
        }

        internal static string GetPublishOutputDirectory(FRFrameBuildContext context)
        {
            string customRoot = RequireBuildProfile(context).publishOutputRoot;
            string root = string.IsNullOrEmpty(customRoot) ? context.OutputRoot : customRoot;
            return Path.Combine(FRFramePackageRelease.TargetDirectory(root, context.BuildTarget), "PublishPackage");
        }

        private static string ResolveMainFullPackageName(FRFrameBuildProfile profile)
        {
            return profile.mainFullPackageNamePattern.Replace("{Version}", profile.packageVersion);
        }

        private static string ResolveMainPatchPackageName(FRFrameBuildProfile profile, string fromVersion)
        {
            return profile.mainPatchPackageNamePattern
                .Replace("{FromVersion}", fromVersion)
                .Replace("{ToVersion}", profile.packageVersion);
        }

        private static FRFrameBuildProfile RequireBuildProfile(FRFrameBuildContext context)
        {
            if (context.BuildProfile == null)
            {
                throw new InvalidOperationException("FRFrame Build Profile is required.");
            }

            return context.BuildProfile;
        }
    }
}
#endif
