#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class LssEventStream
{
    private static readonly TimeSpan HeartbeatTimeout = TimeSpan.FromSeconds(65);
    private const int MaxEventLength = 2 * 1024 * 1024;

    internal static async Task Listen(string room, string access, string executor, string lastEventId,
        IProgress<(string Type, JObject Data, string Id)> notifications, CancellationToken token)
    {
        using var response = await LssCharacterApi.OpenEvents(room, access, executor, lastEventId, token).ConfigureAwait(false);
        using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var reader = new StreamReader(body, Encoding.UTF8, true, 4096, leaveOpen: true);
        using var close = watchdog.Token.Register(body.Dispose);
        watchdog.CancelAfter(HeartbeatTimeout);
        notifications.Report(("connected", null, null));
        await ReadEvents(reader, notifications, watchdog).ConfigureAwait(false);
    }

    private static async Task ReadEvents(StreamReader reader, IProgress<(string Type, JObject Data, string Id)> notifications,
        CancellationTokenSource watchdog)
    {
        var data = new StringBuilder();
        string type = null, id = null;
        while (!watchdog.IsCancellationRequested)
        {
            string line = await reader.ReadLineAsync().ConfigureAwait(false);
            if (line == null) return;
            watchdog.CancelAfter(HeartbeatTimeout);
            if (line.Length == 0)
            {
                if (data.Length > 0 && (type is "roster" or "character" or "command" or "roll" or "roll.executor" or "roll.request" or "spell.cast"))
                {
                    using var input = new StringReader(data.ToString());
                    using var json = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
                    notifications.Report((type, JObject.Load(json), id));
                }
                data.Clear();
                type = id = null;
                continue;
            }

            int separator = line.IndexOf(':');
            string field = separator < 0 ? line : line.Substring(0, separator);
            int start = separator < 0 ? line.Length : separator + 1;
            if (start < line.Length && line[start] == ' ') start++;
            if (field == "event")
                type = line.Substring(start);
            else if (field == "id")
                id = line.Substring(start);
            else if (field == "data")
            {
                if (data.Length + line.Length - start + 1 > MaxEventLength)
                    throw new LssException("LSS прислал слишком большое событие.");
                data.Append(line, start, line.Length - start).Append('\n');
            }
        }
    }
}
#endif
