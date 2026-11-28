using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class DiceboundWebBuild
{
    private const long PagesFileLimit = 25L * 1024 * 1024;
    private const int PagesUploadFileLimit = 1000;

    [MenuItem("Dicebound/Build Web for Cloudflare Pages")]
    public static void Build()
    {
        if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.WebGL, BuildTarget.WebGL))
            throw new InvalidOperationException("Install Web Build Support for this Unity Editor.");
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.WebGL)
            throw new InvalidOperationException("Switch to Web in File > Build Profiles before building.");

        string output = Path.GetFullPath(Path.Combine("Builds", "Web", Guid.NewGuid().ToString("N").Substring(0, 8)));
        var previousCompression = PlayerSettings.WebGL.compressionFormat;
        bool previousFallback = PlayerSettings.WebGL.decompressionFallback;
        BuildReport report;
        try
        {
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
            PlayerSettings.WebGL.decompressionFallback = true;
            report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                locationPathName = output,
                target = BuildTarget.WebGL,
                options = BuildOptions.None
            });
        }
        finally
        {
            PlayerSettings.WebGL.compressionFormat = previousCompression;
            PlayerSettings.WebGL.decompressionFallback = previousFallback;
        }

        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("Dicebound Web build failed: " + report.summary.result);
        if (!File.Exists(Path.Combine(output, "index.html")))
            throw new InvalidOperationException($"The Web build is missing index.html in {output}.");

        string desktopWebView = Path.Combine(output, "StreamingAssets", "LssWebView");
        if (Directory.Exists(desktopWebView))
            Directory.Delete(desktopWebView, recursive: true);
        foreach (string debugDirectory in Directory.GetDirectories(output, "*_BurstDebugInformation_DoNotShip"))
            Directory.Delete(debugDirectory, recursive: true);
        File.Copy("Assets/Resources/Fonts/LiberationSans - OFL.txt",
            Path.Combine(output, "LiberationSans-OFL.txt"));

        var files = new DirectoryInfo(output).GetFiles("*", SearchOption.AllDirectories);
        var oversizedFiles = files.Where(file => file.Length > PagesFileLimit)
            .Select(file => $"{Path.GetRelativePath(output, file.FullName)} ({file.Length / 1048576.0:F1} MiB)").ToArray();
        if (files.Length > PagesUploadFileLimit || oversizedFiles.Length > 0)
            throw new InvalidOperationException(
                $"Cloudflare Pages Direct Upload limits exceeded in {output}. " +
                $"Files: {files.Length}/{PagesUploadFileLimit}. Over 25 MiB: {string.Join(", ", oversizedFiles)}");

        Debug.Log("Dicebound Web build ready for Cloudflare Pages: " + output);
    }
}
