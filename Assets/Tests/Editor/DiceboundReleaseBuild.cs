using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

public static class DiceboundReleaseBuild
{
    public static void BuildWindows()
    {
        Run(BuildTarget.StandaloneWindows64);
    }

    public static void BuildWebGL()
    {
        Run(BuildTarget.WebGL);
    }

    private static void Run(BuildTarget target)
    {
        var args = Environment.GetCommandLineArgs();
        int versionArgument = Array.IndexOf(args, "-diceboundVersion");
        string version = versionArgument < 0 ? PlayerSettings.bundleVersion : ReadArgument(args, versionArgument);
        if (!Regex.IsMatch(version, @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z"))
            throw new ArgumentException("Expected a release version in major.minor.patch format.");
        int outputArgument = Array.IndexOf(args, "-diceboundOutput");
        string output = outputArgument < 0 ? (target == BuildTarget.WebGL ? $"Builds/{version}/Web" : $"Builds/{version}/Windows-x64/Dicebound.exe") : ReadArgument(args, outputArgument);
        string previousVersion = PlayerSettings.bundleVersion;
        var previousCompression = PlayerSettings.WebGL.compressionFormat;
        bool previousFallback = PlayerSettings.WebGL.decompressionFallback;
        string previousTemplate = PlayerSettings.WebGL.template;
        PlayerSettings.bundleVersion = version;
        try { Build(version, output, target); }
        finally
        {
            PlayerSettings.bundleVersion = previousVersion;
            PlayerSettings.WebGL.compressionFormat = previousCompression;
            PlayerSettings.WebGL.decompressionFallback = previousFallback;
            PlayerSettings.WebGL.template = previousTemplate;
        }
    }

    private static string ReadArgument(string[] args, int index) => index + 1 < args.Length
        ? args[index + 1] : throw new ArgumentException($"Missing value for {args[index]}.");

    private static void Build(string version, string output, BuildTarget buildTarget)
    {
        var icon = AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Resources/Branding/dicebound-icon.png");
        if (icon == null) throw new Exception("Dicebound application icon is missing.");
        foreach (var target in new[] { UnityEditor.Build.NamedBuildTarget.Unknown, UnityEditor.Build.NamedBuildTarget.Standalone })
        {
            int count = PlayerSettings.GetIconSizes(target, IconKind.Any).Length;
            PlayerSettings.SetIcons(target, Enumerable.Repeat(icon, Mathf.Max(1, count)).ToArray(), IconKind.Any);
        }
        AssetDatabase.SaveAssets();
        if (buildTarget == BuildTarget.WebGL)
        {
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Brotli;
            PlayerSettings.WebGL.decompressionFallback = true;
            PlayerSettings.WebGL.template = "PROJECT:Dicebound";
        }
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
            locationPathName = output,
            target = buildTarget,
            options = BuildOptions.None
        });
        var summary = report.summary;
        Directory.CreateDirectory("Logs");
        File.WriteAllText($"Logs/release-{version}-{buildTarget}-build-result.json", JsonUtility.ToJson(new Result
        {
            version = version, result = summary.result.ToString(),
            errors = summary.totalErrors, warnings = summary.totalWarnings,
            bytes = summary.totalSize, seconds = summary.totalTime.TotalSeconds,
            output = Path.GetFullPath(output)
        }, true));
        if (summary.result != BuildResult.Succeeded)
            throw new Exception("Release build failed: " + summary.result);
        if (buildTarget == BuildTarget.WebGL)
            File.WriteAllText(Path.Combine(output, "version.json"), "{\"version\":\"" + version + "\"}");
    }

    [Serializable]
    private class Result
    {
        public string version, result, output;
        public int errors, warnings;
        public ulong bytes;
        public double seconds;
    }
}
