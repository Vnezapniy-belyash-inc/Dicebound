#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

internal sealed partial class LssPrototypeSession
{
    private readonly Dictionary<string, JObject> _sheets = new();
    private CancellationTokenSource _eventStream;
    private bool _recheckPending;
    private int _rosterRevision;

    internal string EventStatus { get; private set; }

    private async void StartEvents()
    {
        if (_eventStream != null || !Host || !Connected) return;
        using var stream = new CancellationTokenSource();
        _eventStream = stream;
        var token = stream.Token;
        string room = _room;
        string access = _access;
        var backoff = TimeSpan.FromSeconds(1);
        try
        {
            while (!token.IsCancellationRequested)
            {
                var started = DateTimeOffset.UtcNow;
                var wait = backoff;
                EventStatus = "Подключаем поток LSS…";
                var progress = new Progress<(string Type, JObject Data, string Id)>(message =>
                {
                    if (!token.IsCancellationRequested && Host && ActiveLobbyId == _lobbyId)
                        ApplyEvent(message.Type, message.Data, message.Id);
                });
                try { await LssEventStream.Listen(room, access, _acceptRolls && HasCommandScope ? _rollExecutor : null, _lastEventId, progress, token); }
                catch (LssException error) when (error.Status == 401 || error.Status == 403)
                {
                    if (!token.IsCancellationRequested)
                    {
                        if (error.Status == 401) _expiry = DateTimeOffset.UtcNow;
                        else
                        {
                            CloseConnection(forget: true);
                            Status = error.Message;
                        }
                    }
                    return;
                }
                catch (LssException error) when (error.Status == 429)
                {
                    if (error.Wait > wait) wait = error.Wait.Value;
                }
                catch (Exception)
                {
                    // API data, HTTP failures and cancellation are handled without printing the stream.
                }
                if (token.IsCancellationRequested) return;
                _executorReady = false;
                EventStatus = "Поток LSS прерван. Переподключаемся…";
                if (DateTimeOffset.UtcNow - started > TimeSpan.FromSeconds(30))
                    backoff = TimeSpan.FromSeconds(1);
                await Task.Delay(wait, token);
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (_eventStream == stream) _eventStream = null;
        }
    }

    private void StopEvents()
    {
        _eventStream?.Cancel();
        _eventStream = null;
        _recheckPending = false;
        EventStatus = null;
    }

    private void ApplyEvent(string type, JObject payload, string eventId)
    {
        switch (type)
        {
            case "connected":
                EventStatus = "Автообновление подключено.";
                _recheckPending = HasPending;
                break;
            case "roster":
                if (payload["characters"] is JArray roster)
                {
                    _rosterRevision++;
                    ApplyRoster(roster);
                }
                break;
            case "character":
                string id = (string)payload["characterId"];
                if (!string.IsNullOrEmpty(id) && Characters?.Any(c => (string)c["characterId"] == id) == true)
                    StoreSheet(payload, updateStatus: !Busy && !HasPending);
                break;
            case "command":
                if (HasPending)
                {
                    var pending = _pending[_room];
                    if ((string)payload["requestId"] == pending.Id && (string)payload["characterId"] == pending.Character
                        && IsFinalReceipt(payload) && pending.Receipt == null)
                        pending.Receipt = payload;
                }
                break;
            default:
                HandleRollEvent(type, payload, eventId);
                break;
        }
    }

    private static bool IsFinalReceipt(JObject receipt) =>
        (string)receipt?["phase"] is "saved" or "unchanged" or "rejected";

    private void ApplyRoster(JArray roster)
    {
        Characters = roster;
        if (roster.Count > 0 && Status == "В комнате пока нет персонажей.") Status = "Комната подключена.";
        var ids = new HashSet<string>(roster.Select(c => (string)c["characterId"]));
        foreach (string removed in _sheets.Keys.Where(id => !ids.Contains(id)).ToArray())
            _sheets.Remove(removed);
        if (!ids.Contains(CharacterId))
        {
            CharacterId = (string)roster.FirstOrDefault()?["characterId"];
            Sheet = CharacterId != null && _sheets.TryGetValue(CharacterId, out var cached) ? cached : null;
        }
        if (CharacterId == null && !Busy && !HasPending)
            Status = "В комнате пока нет персонажей.";
    }

    private void StoreSheet(JObject sheet, bool updateStatus)
    {
        string id = (string)sheet["characterId"];
        if (string.IsNullOrEmpty(id) || Characters?.Any(c => (string)c["characterId"] == id) != true) return;
        if (_sheets.TryGetValue(id, out var previous) && IsOlderSheet(sheet, previous)) return;
        _sheets[id] = sheet;
        if (id != CharacterId) return;
        Sheet = sheet;
        ReadAt = DateTimeOffset.Now;
        if (updateStatus)
            Status = (string)sheet["freshness"] == "current" && sheet["snapshot"] is JObject
                ? "Снимок актуален."
                : "Снимок отсутствует или устарел. Откройте лист и обновите.";
    }

    private static bool IsOlderSheet(JObject latest, JObject previous)
    {
        var currentVersion = latest["serverVersion"];
        var previousVersion = previous["serverVersion"];
        if (!AtLeast(currentVersion, previousVersion))
            return true;
        if (!AtLeast(previousVersion, currentVersion)) return false;
        return previous["snapshotVersion"]?.Type == JTokenType.String
            && !AtLeast(latest["snapshotVersion"], previous["snapshotVersion"]);
    }
}
#endif
