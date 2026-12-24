#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine.Networking;

internal static class LssCharacterApi
{
    private const string Redirect = "https://dicebound.website.yandexcloud.net/lss-callback/";
    private const string Callback = "dicebound://oauth?";
    private const string CanonicalCallback = "dicebound://oauth/?";
    private const string Host = "https://api.longstoryshort.app";
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(10) };

    internal static async Task<byte[]> ReadPortrait(string source, CancellationToken token)
    {
        if (!Uri.TryCreate(new Uri("https://longstoryshort.app/"), source, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !(uri.Host == "longstoryshort.app" || uri.Host.EndsWith(".longstoryshort.app", StringComparison.Ordinal)))
            return null;
        using var output = new MemoryStream();
        using var request = new UnityWebRequest(uri.AbsoluteUri, "GET", new PortraitDownload(output), null);
        request.redirectLimit = 0;
        request.timeout = 10;
        var operation = request.SendWebRequest();
        while (!operation.isDone)
        {
            token.ThrowIfCancellationRequested();
            await Task.Yield();
        }
        return request.result == UnityWebRequest.Result.Success ? output.ToArray() : null;
    }

    private sealed class PortraitDownload : DownloadHandlerScript
    {
        private readonly MemoryStream _output;

        internal PortraitDownload(MemoryStream output) : base(new byte[8192]) => _output = output;

        protected override bool ReceiveData(byte[] data, int length)
        {
            if (data == null || length < 0 || _output.Length + length > TokenImageSync.MaxPortraitBytes) return false;
            _output.Write(data, 0, length);
            return true;
        }
    }

    internal static async Task<JObject> Authorize(string externalId, string roomName, string roomId, CancellationToken token)
    {
        string state = RandomValue();
        string verifier = RandomValue();
        using var sha = SHA256.Create();
        string challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = "dicebound",
            ["redirect_uri"] = Redirect,
            ["scope"] = "room:read room:command",
            ["ext_room_id"] = externalId,
            ["room_name"] = roomName,
            ["state"] = state,
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256"
        };

        if (!string.IsNullOrEmpty(roomId)) query["room_id"] = roomId;
        string authorizeUrl = "https://longstoryshort.app/oauth/authorize/?" + string.Join("&",
            query.Select(pair => pair.Key + "=" + Uri.EscapeDataString(pair.Value)));
        string link = await LssWindowsCallback.Receive(authorizeUrl, state, token);
        if (!TryParseCallback(link, state, out var code))
            throw new LssException("Ответ браузера не соответствует текущей попытке входа.");
        token.ThrowIfCancellationRequested();
        if (code == null)
            throw new LssException("Подключение отменено в браузере.");

        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = "dicebound",
            ["redirect_uri"] = Redirect,
            ["code_verifier"] = verifier
        });
        return await Send(HttpMethod.Post, Host + "/oauth/token", null, form, token);
    }

    private static bool TryParseCallback(string link, string state, out string code)
    {
        code = null;
        // Windows inserts the slash when opening a URL with an empty path.
        if (link.StartsWith(CanonicalCallback, StringComparison.OrdinalIgnoreCase))
            link = Callback + link.Substring(CanonicalCallback.Length);
        if (!link.StartsWith(Callback, StringComparison.OrdinalIgnoreCase) || link.Contains('#') ||
            link.Any(char.IsControl))
            return false;

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in link.Substring(Callback.Length).Split('&'))
        {
            int separator = field.IndexOf('=');
            if (separator <= 0) return false;
            string name = WebUtility.UrlDecode(field.Substring(0, separator));
            string value = WebUtility.UrlDecode(field.Substring(separator + 1));
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || !values.TryAdd(name, value))
                return false;
        }
        if (values.Count != 2 || !values.TryGetValue("state", out var received) || received != state)
            return false;
        return values.TryGetValue("code", out code) ||
            (values.TryGetValue("error", out var error) && error == "access_denied");
    }

    private static string RandomValue()
    {
        var bytes = new byte[32];
        using var random = RandomNumberGenerator.Create();
        random.GetBytes(bytes);
        return Base64Url(bytes);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static Task<JObject> RoomRequest(string room, string access, string route, JObject json,
        CancellationToken token)
    {
        string url = RoomUrl(room) + route;
        return Send(json == null ? HttpMethod.Get : HttpMethod.Post, url, access,
            json == null ? null : new StringContent(json.ToString(Formatting.None), Encoding.UTF8, "application/json"), token);
    }

    internal static Task<JObject> RenewAccess(string refreshToken, string refreshId, CancellationToken token)
    {
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = "dicebound",
            ["refresh_token"] = refreshToken,
            ["refresh_id"] = refreshId
        });
        return Send(HttpMethod.Post, Host + "/oauth/token", null, form, token);
    }

    private static string RoomUrl(string room) => Host + "/character-api/v1/rooms/" + Uri.EscapeDataString(room);

    internal static async Task<HttpResponseMessage> OpenEvents(string room, string access, string executor, string lastEventId, CancellationToken token)
    {
        string url = RoomUrl(room) + "/events";
        if (!string.IsNullOrEmpty(executor)) url += "?rollExecutor=" + Uri.EscapeDataString(executor);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(lastEventId) && lastEventId.Length <= 256 && !lastEventId.Any(char.IsControl))
            request.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            using (response) throw ResponseError(response);
        }
        if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
        {
            response.Dispose();
            throw new LssException("LSS не открыл поток событий.");
        }
        return response;
    }

    private static async Task<JObject> Send(HttpMethod method, string url, string access,
        HttpContent content, CancellationToken token)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        if (access != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await Http.SendAsync(request, token);
        if (!response.IsSuccessStatusCode) throw ResponseError(response);
        using var input = new StringReader(await response.Content.ReadAsStringAsync());
        using var reader = new JsonTextReader(input) { DateParseHandling = DateParseHandling.None };
        return JObject.Load(reader);
    }

    private static LssException ResponseError(HttpResponseMessage response)
    {
        int status = (int)response.StatusCode;
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan? wait = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow;
        return new LssException(status switch
        {
            401 => "Доступ истёк. Подключитесь к LSS снова.",
            403 => "LSS отказал в доступе к комнате или операции.",
            429 => wait.HasValue
                ? $"Лимит запросов LSS. Подождите {Math.Max(1, Math.Ceiling(wait.Value.TotalSeconds))} с."
                : "Лимит запросов LSS. Повторите позже.",
            _ => $"LSS вернул HTTP {status}."
        }, status, wait);
    }
}

internal sealed class LssException : Exception
{
    internal int Status { get; }
    internal TimeSpan? Wait { get; }

    internal LssException(string message, int status = 0, TimeSpan? wait = null) : base(message)
    {
        Status = status;
        Wait = wait;
    }
}
#endif
