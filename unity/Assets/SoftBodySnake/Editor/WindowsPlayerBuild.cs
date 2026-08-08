using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace SoftBodySnake.Editor
{
    /// <summary>
    /// Reproducible Windows x64 builds. The Unity 6.0.5 player ships NGX
    /// 310.5.3; release 310.7.0 is fetched from NVIDIA's official SDK and
    /// replaces only the built player's runtime DLL.
    /// </summary>
    public static class WindowsPlayerBuild
    {
        public const string DlssVersion = "310.7.0";
        public const string DlssSha256 = "BE6E434A94CA32499515EB62CA0E6C274526055D568D0426E4C652DCDFB6EE6E";

        private const string DlssArchiveUrl =
            "https://github.com/NVIDIA/DLSS/releases/download/v310.7.0/ngx_dlss_demo_windows.zip";
        private const string DlssArchiveEntry =
            "DLSS_Sample_App/bin/ngx_dlss_demo/nvngx_dlss.dll";
        private const string NvidiaLicenseUrl =
            "https://raw.githubusercontent.com/NVIDIA/DLSS/main/LICENSE.txt";

        [MenuItem("Soft Body Snake/Build/Windows x64 Development")]
        public static void BuildDevelopment()
        {
            Build("Development", BuildOptions.Development);
        }

        [MenuItem("Soft Body Snake/Build/Windows x64 Profiling")]
        public static void BuildProfiling()
        {
            Build("Profiling", BuildOptions.Development | BuildOptions.ConnectWithProfiler);
        }

        [MenuItem("Soft Body Snake/Build/Windows x64 Release")]
        public static void BuildRelease()
        {
            // Release switches from the iteration-friendly Mono backend to
            // IL2CPP. Unity cannot incrementally reuse a player produced by a
            // different scripting backend, so this must always be a clean build.
            Build("Release", BuildOptions.CleanBuildCache);
        }

        public static void RunBatchDevelopment()
        {
            BuildDevelopment();
        }

        public static void RunBatchRelease()
        {
            BuildRelease();
        }

        public static string EnsureLatestDlssRuntime()
        {
            string cacheDirectory = CacheDirectory;
            string cachedDll = Path.Combine(cacheDirectory, "nvngx_dlss.dll");
            string cachedLicense = Path.Combine(cacheDirectory, "NVIDIA_RTX_SDK_LICENSE.txt");
            Directory.CreateDirectory(cacheDirectory);

            if (!File.Exists(cachedDll) || !HasExpectedHash(cachedDll))
            {
                string archive = Path.Combine(Path.GetTempPath(),
                    $"soft-body-snake-dlss-{DlssVersion}-{Guid.NewGuid():N}.zip");
                try
                {
                    UnityEngine.Debug.Log($"Downloading NVIDIA DLSS SDK {DlssVersion} from {DlssArchiveUrl}");
                    Download(DlssArchiveUrl, archive);
                    using (ZipArchive zip = ZipFile.OpenRead(archive))
                    {
                        ZipArchiveEntry entry = zip.GetEntry(DlssArchiveEntry);
                        if (entry == null)
                            throw new BuildFailedException($"DLSS archive does not contain {DlssArchiveEntry}.");
                        using (Stream input = entry.Open())
                        using (FileStream output = File.Create(cachedDll))
                            input.CopyTo(output);
                    }
                }
                finally
                {
                    if (File.Exists(archive))
                        File.Delete(archive);
                }

                if (!HasExpectedHash(cachedDll))
                {
                    File.Delete(cachedDll);
                    throw new BuildFailedException(
                        $"DLSS {DlssVersion} SHA-256 verification failed. Expected {DlssSha256}.");
                }
            }

            if (!File.Exists(cachedLicense))
                Download(NvidiaLicenseUrl, cachedLicense);

            UnityEngine.Debug.Log(
                $"NVIDIA_DLSS_RUNTIME_READY version={DlssVersion} sha256={DlssSha256}");
            return cachedDll;
        }

        public static void InstallRuntimeNextToPlayer(string executablePath)
        {
            string source = EnsureLatestDlssRuntime();
            string outputDirectory = Path.GetDirectoryName(executablePath);
            if (string.IsNullOrEmpty(outputDirectory))
                throw new BuildFailedException($"Invalid Windows player path: {executablePath}");

            string destination = Path.Combine(outputDirectory, "nvngx_dlss.dll");
            File.Copy(source, destination, true);
            string license = Path.Combine(CacheDirectory, "NVIDIA_RTX_SDK_LICENSE.txt");
            File.Copy(license, Path.Combine(outputDirectory, "NVIDIA_RTX_SDK_LICENSE.txt"), true);

            if (!HasExpectedHash(destination))
                throw new BuildFailedException("Built player contains an unexpected nvngx_dlss.dll.");
            UnityEngine.Debug.Log($"NVIDIA_DLSS_PLAYER_RUNTIME version={DlssVersion} path={destination}");
        }

        private static string CacheDirectory => Path.GetFullPath(Path.Combine(
            Application.dataPath,
            "..",
            "Library",
            "SoftBodySnake",
            "DLSS",
            DlssVersion));

        private static void Build(string configuration, BuildOptions options)
        {
            EnsureLatestDlssRuntime();
            // Release gameplay spends substantial time in managed deformation
            // and trail code. IL2CPP gives those loops native code generation;
            // development builds retain Mono for fast iteration and profiling.
            PlayerSettings.SetScriptingBackend(
                NamedBuildTarget.Standalone,
                configuration == "Release"
                    ? ScriptingImplementation.IL2CPP
                    : ScriptingImplementation.Mono2x);
            string projectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string executable = Path.Combine(
                projectRoot,
                "Builds",
                "Windows",
                configuration,
                "SoftBodySnake.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(executable));

            EditorBuildSettingsScene[] scenes = Array.FindAll(
                EditorBuildSettings.scenes,
                scene => scene.enabled && !string.IsNullOrEmpty(scene.path));
            string[] scenePaths = Array.ConvertAll(scenes, scene => scene.path);
            if (scenePaths.Length == 0)
                throw new BuildFailedException("No enabled scenes are present in Build Settings.");

            var buildOptions = new BuildPlayerOptions
            {
                scenes = scenePaths,
                locationPathName = executable,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = options
            };

            BuildReport report = BuildPipeline.BuildPlayer(buildOptions);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new BuildFailedException(
                    $"Windows {configuration} build failed: {report.summary.result}, " +
                    $"errors={report.summary.totalErrors}.");
            }

            InstallRuntimeNextToPlayer(executable);
            UnityEngine.Debug.Log(
                $"SOFTBODY_SNAKE_WINDOWS_BUILD_COMPLETE configuration={configuration} " +
                $"bytes={report.summary.totalSize} path={executable}");
        }

        private static void Download(string url, string destination)
        {
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromMinutes(15);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("SoftBodySnake-UnityBuild/1.0");
                using (HttpResponseMessage response = client.GetAsync(
                           url,
                           HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                {
                    response.EnsureSuccessStatusCode();
                    using (Stream input = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (FileStream output = File.Create(destination))
                        input.CopyTo(output);
                }
            }
        }

        private static bool HasExpectedHash(string path)
        {
            if (!File.Exists(path))
                return false;
            using (SHA256 sha = SHA256.Create())
            using (FileStream stream = File.OpenRead(path))
            {
                string actual = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", string.Empty);
                return string.Equals(actual, DlssSha256, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public sealed class DlssPlayerBuildProcessor : IPreprocessBuildWithReport, IPostprocessBuildWithReport
    {
        public int callbackOrder => 1000;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform == BuildTarget.StandaloneWindows64)
                WindowsPlayerBuild.EnsureLatestDlssRuntime();
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform == BuildTarget.StandaloneWindows64)
                WindowsPlayerBuild.InstallRuntimeNextToPlayer(report.summary.outputPath);
        }
    }
}
