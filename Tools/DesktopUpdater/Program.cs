using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

[SupportedOSPlatform("windows")]
internal static class Program
{
    private const int InstallUpdateExitCode = 42;

    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--dicebound-update-worker")
            return RunWorker(args).GetAwaiter().GetResult();

        if (args.Length != 0 && args[0].StartsWith("dicebound:", StringComparison.OrdinalIgnoreCase))
            return args.Length == 1 ? LssProtocol.Forward(args[0]) : 2;
        if (args.Length == 2 && args[0] == "--dicebound-lss-listen")
            return LssProtocol.Listen(args[1]).GetAwaiter().GetResult();
        if (args.Length == 1 && args[0] == "--dicebound-lss-unregister")
        {
            LssProtocol.Unregister();
            return 0;
        }

        VelopackApp.Build().SetAutoApplyOnStartup(false)
            .OnBeforeUninstallFastCallback(_ => LssProtocol.Unregister()).Run();
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "..", "Update.exe")))
            LssProtocol.Register();

        string gamePath = Path.Combine(AppContext.BaseDirectory, "Dicebound.exe");
        var start = new ProcessStartInfo(gamePath) { WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false };
        start.Environment["DICEBOUND_DESKTOP_LAUNCHER"] = Environment.ProcessPath!;
        foreach (var argument in args)
            start.ArgumentList.Add(argument);

        while (true)
        {
            using var game = Process.Start(start)!;
            game.WaitForExit();
            if (game.ExitCode != InstallUpdateExitCode)
                return game.ExitCode;

            try
            {
                var manager = CreateManager();
                if (manager.UpdatePendingRestart is { } pending)
                {
                    manager.WaitExitThenApplyUpdates(pending, restart: true, restartArgs: args);
                    return 0;
                }
            }
            catch (Exception)
            {
                // Relaunch the current game and report that installation could not start.
            }
            start.Environment["DICEBOUND_UPDATE_RESTART_FAILED"] = "1";
        }
    }

    private static async Task<int> RunWorker(string[] args)
    {
        using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
        try
        {
            var manager = CreateManager();
            if (!manager.IsInstalled)
                return args.Length == 2 && args[1] == "check" ? 0 : 2;

            if (args.Length == 2 && args[1] == "check")
            {
                var update = await manager.CheckForUpdatesAsync();
                if (update != null)
                    output.WriteLine($"available {update.TargetFullRelease.Version}");
                return 0;
            }

            if (args.Length == 3 && args[1] == "download")
            {
                var update = await manager.CheckForUpdatesAsync();
                if (update == null)
                    return 2;
                if (update.TargetFullRelease.Version.ToString() != args[2])
                {
                    output.WriteLine($"available {update.TargetFullRelease.Version}");
                    return 2;
                }

                await manager.DownloadUpdatesAsync(update, percent => output.WriteLine($"progress {percent}"));
                return 0;
            }

            return 2;
        }
        catch (Exception exception)
        {
            output.WriteLine($"error {exception.GetType().Name}: {exception.Message.Replace('\r', ' ').Replace('\n', ' ')}");
            return 1;
        }
    }

    private static UpdateManager CreateManager()
    {
        string source = typeof(Program).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "DiceboundUpdateSource").Value!;
        var locator = new WindowsVelopackLocator(processImpl: null, customLog: null);
        return source.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            ? new UpdateManager(new GithubSource(source, null, false), locator: locator)
            : new UpdateManager(source, locator: locator);
    }
}
