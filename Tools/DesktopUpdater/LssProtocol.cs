using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

[SupportedOSPlatform("windows")]
internal static class LssProtocol
{
    private const string Key = @"Software\Classes\dicebound";
    private const string Owner = "Dicebound.LssOAuth";
    private const string Prefix = "dicebound://oauth?";
    private const string CanonicalCallback = "dicebound://oauth/?";
    private const int MaxCallbackSize = 8192;
    private static string Command => $"\"{Environment.ProcessPath}\" \"%1\"";

    internal static bool Register()
    {
        try
        {
            using var effective = Registry.ClassesRoot.OpenSubKey("dicebound");
            using var existing = Registry.CurrentUser.OpenSubKey(Key);
            if ((effective != null || existing != null) && !IsOwned(existing, out var command))
                return false;
            if (IsOwned(existing, out var current) && File.Exists(current.Split('"')[1]))
                return true;

            using var protocol = Registry.CurrentUser.CreateSubKey(Key);
            protocol.SetValue("DiceboundOwner", Owner);
            protocol.SetValue("", "URL:Dicebound");
            protocol.SetValue("URL Protocol", "");
            using var handler = protocol.CreateSubKey(@"shell\open\command");
            handler.SetValue("", Command);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool IsOwned(RegistryKey? protocol, out string command)
    {
        using var key = protocol?.OpenSubKey(@"shell\open\command");
        command = key?.GetValue("") as string ?? "";
        return Equals(protocol?.GetValue("DiceboundOwner"), Owner)
            && Regex.IsMatch(command, "\\A\"[^\"\\r\\n]+[\\\\/]DiceboundLauncher\\.exe\" \"%1\"\\z",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static void Unregister()
    {
        try
        {
            using (var protocol = Registry.CurrentUser.OpenSubKey(Key))
                if (!IsOwned(protocol, out var command) || !string.Equals(command, Command, StringComparison.OrdinalIgnoreCase))
                    return;
            Registry.CurrentUser.DeleteSubKeyTree(Key, throwOnMissingSubKey: false);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
    }

    private static bool IsState(string value) =>
        Regex.IsMatch(value, @"\A[A-Za-z0-9_-]{43}\z", RegexOptions.CultureInvariant);

    private static string? ReadState(string link)
    {
        // Windows inserts the slash when opening a URL with an empty path.
        if (link.StartsWith(CanonicalCallback, StringComparison.OrdinalIgnoreCase))
            link = Prefix + link.Substring(CanonicalCallback.Length);
        if (Encoding.UTF8.GetByteCount(link) > MaxCallbackSize ||
            !link.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) || link.Contains('#') ||
            link.Any(char.IsControl))
            return null;

        var states = link[Prefix.Length..].Split('&')
            .Select(field => field.Split('=', 2))
            .Where(pair => WebUtility.UrlDecode(pair[0]) == "state").ToArray();
        if (states.Length != 1 || states[0].Length != 2)
            return null;

        string state = WebUtility.UrlDecode(states[0][1]);
        return IsState(state) ? state : null;
    }

    internal static async Task<int> Listen(string state)
    {
        if (!IsState(state)) return 2;
        if (!Register()) return 3;
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            using var pipe = new NamedPipeServerStream("Dicebound.Lss." + state, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await output.WriteLineAsync("ready");
            byte[] buffer = new byte[MaxCallbackSize + 1];
            while (!timeout.IsCancellationRequested)
            {
                await pipe.WaitForConnectionAsync(timeout.Token);
                int length = 0;
                while (length < buffer.Length)
                {
                    int read = await pipe.ReadAsync(buffer.AsMemory(length), timeout.Token);
                    if (read == 0) break;
                    length += read;
                }

                string link = Encoding.UTF8.GetString(buffer, 0, length);
                if (ReadState(link) == state)
                {
                    await output.WriteLineAsync(Convert.ToBase64String(buffer, 0, length));
                    return 0;
                }
                pipe.Disconnect();
            }
            return 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return 1;
        }
    }

    internal static int Forward(string link)
    {
        string? state = ReadState(link);
        if (state == null) return 2;

        try
        {
            using var pipe = new NamedPipeClientStream(".", "Dicebound.Lss." + state,
                PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            pipe.Write(Encoding.UTF8.GetBytes(link));
            return 0;
        }
        catch (Exception error) when (error is IOException or TimeoutException or UnauthorizedAccessException)
        {
            MessageBoxW(IntPtr.Zero, "Откройте хост Dicebound и повторите подключение LSS.", "Dicebound", 0x30);
            return 1;
        }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr hwnd, string message, string title, uint type);
}
