#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

internal static class LssWindowsCallback
{
    private static string Launcher
    {
        get
        {
#if UNITY_EDITOR_WIN
            return Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/LssEditorBridge/DiceboundLauncher.exe"));
#else
            return Environment.GetEnvironmentVariable("DICEBOUND_DESKTOP_LAUNCHER");
#endif
        }
    }

    internal static bool IsAvailable => File.Exists(Launcher);

    internal static async Task<string> Receive(string url, string state, CancellationToken token)
    {
        string launcher = Launcher;
        if (!File.Exists(launcher))
            throw new LssException("Не найден обработчик возврата LSS. Подготовьте его для редактора или откройте игру через лаунчер.");

        var startInfo = new ProcessStartInfo(launcher, "--dicebound-lss-listen " + state)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(launcher)
        };

        using var process = Process.Start(startInfo)
            ?? throw new LssException("Не удалось запустить обработчик LSS.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        using var cancel = timeout.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        });

        string ready = await process.StandardOutput.ReadLineAsync();
        token.ThrowIfCancellationRequested();
        if (ready != "ready")
            throw new LssException("Не удалось открыть обработчик LSS. Проверьте регистрацию протокола dicebound в Windows.");

        Application.OpenURL(url);
        string response = await process.StandardOutput.ReadLineAsync();
        token.ThrowIfCancellationRequested();
        if (response == null)
            throw new LssException("Ответ браузера не получен. Повторите вход и разрешите браузеру открыть Dicebound.");
        if (response.Length > 10924)
            throw new LssException("Получен некорректный ответ браузера.");
        return Encoding.UTF8.GetString(Convert.FromBase64String(response));
    }
}
#endif
