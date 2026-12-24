#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Unity.Netcode;
using UnityEngine;

internal sealed partial class LssPrototypeSession : MonoBehaviour
{
    internal const string Damage = "health.damage";
    internal const string Heal = "health.heal";
    private readonly Dictionary<string, PendingCommand> _pending = new();
    private CancellationTokenSource _operation;
    private string _room, _access, _refreshToken, _refreshId;
    private string _scopes;
    private LssCredentialStore _credentials;
    private DateTimeOffset _renewAfter;
    private DateTimeOffset _expiry, _retryAt;

    internal JArray Characters { get; private set; }
    internal JObject Sheet { get; private set; }
    internal string CharacterId { get; private set; }
    internal string RoomCode { get; private set; }
    internal string Status { get; private set; } = "Подключите LSS.";
    internal string LastCommand { get; private set; }
    internal DateTimeOffset ReadAt { get; private set; }
    internal bool Busy => _operation != null;
    internal bool Connected => _access != null && _lobbyId == ActiveLobbyId;
    internal IReadOnlyList<LssSavedRoom> SavedRooms { get; private set; } = Array.Empty<LssSavedRoom>();
    internal string RoomName { get; private set; }
    private LssSavedRoom _creating;
    internal bool HasPending => _room != null && _pending.ContainsKey(_room);
    internal bool CanConnect => Host && LssWindowsCallback.IsAvailable && ActiveLobbyId != null;
    internal string ConnectHint
    {
        get
        {
            if (!Host) return "Подключить LSS может только хост.";
            if (ActiveLobbyId == null) return "Запустите лобби мастера.";
#if UNITY_EDITOR_WIN
            return "Подготовьте обработчик LSS: Tools/LssCallback/Prepare-Editor.ps1.";
#else
            return "Откройте игру через DiceboundLauncher.exe с поддержкой LSS.";
#endif
        }
    }
    private string _lobbyId;
    private static string ActiveLobbyId => GameNetworkManager.Instance?.HostLobbyId;
    internal static string TableStamp => ActiveLobbyId == null ? null
        : ActiveLobbyId + ":" + TokenController.FormationSceneVersion.ToString(CultureInfo.InvariantCulture);

    private static bool Host => NetworkManager.Singleton != null && NetworkManager.Singleton.IsHost;
    private string CharacterRoute => Route(CharacterId);
    private static string Route(string id) => "/characters/" + Uri.EscapeDataString(id);

    private void Update()
    {
        SynchronizeLobby();
        TickTokenSync();
        if (_recheckPending && Connected && !Busy && DateTimeOffset.UtcNow >= _retryAt)
        {
            _recheckPending = false;
            if (HasPending) ReadSheet();
        }
        if (Connected && _eventStream == null && !Busy && !NeedsRenewal)
            StartEvents();
        if (Connected && !Busy && NeedsRenewal && DateTimeOffset.UtcNow >= _renewAfter)
            Run("Обновляем доступ LSS…", EnsureAccess);
    }


    private void OnDestroy() => CloseConnection();

    private void OnApplicationQuit() => CloseConnection();

    internal void Disconnect() => CloseConnection();

    private void CloseConnection(bool forget = false)
    {
        _operation?.Cancel();
        _operation = null;
        StopEvents();
        StopRoomWork();
        _sheets.Clear();
        _tokenBindings.Clear();
        _playerBindings.Clear();
        _sheetKeys.Clear();
        _selectedSheets.Clear();
        _sharedRoomCode.Clear();
        _linkKeys.Clear();
        _linkFeedback.Clear();
        _linkEpoch = System.Guid.NewGuid().ToString("N");
        _playerResults.Clear();
        _spell = null;
        _spellMessages.Clear();
        ClearLabels();
        _access = _room = RoomCode = CharacterId = LastCommand = _refreshToken = _refreshId = _scopes = null;
        _renewAfter = _retryAt = default;
        Characters = null;
        Sheet = null;
        RoomName = null;
        Status = "LSS отключён.";
        if (_credentials == null) return;
        try
        {
            if (forget) _credentials.Forget();
        }
        catch (Exception error) when (error is System.IO.IOException || error is UnauthorizedAccessException)
        {
            Status = "LSS отключён, но Windows не смогла удалить сохранённый доступ.";
        }
        finally
        {
            _credentials.Dispose();
            _credentials = null;
        }
    }

    private void SynchronizeLobby()
    {
        string lobby = ActiveLobbyId;
        if (_lobbyId == lobby) return;
        CloseConnection();
        _pending.Clear();
        _creating = null;
        _lobbyId = lobby;
        if (lobby == null) return;
        Status = "Выберите сохранённую комнату или создайте новую.";
        try { SavedRooms = LssRoomDirectory.Load(); }
        catch (Exception error) when (IsRoomStorageError(error))
        {
            Status = "Не удалось открыть список комнат LSS.";
        }
    }

    private static bool IsRoomStorageError(Exception error) => error is LssException ||
        error is System.IO.IOException || error is UnauthorizedAccessException || error is Newtonsoft.Json.JsonException;

    internal void CreateRoom(string name)
    {
        SynchronizeLobby();
        if (!CanConnect || Connected || Busy || DateTimeOffset.UtcNow < _retryAt) return;
        name = name?.Trim();
        if (!LssRoomDirectory.IsValidName(name))
        {
            Status = "Введите название комнаты LSS длиной от 1 до 128 символов.";
            return;
        }
        // A lost browser return must not create another remote room when retrying the same name.
        if (_creating?.Name != name)
            _creating = new LssSavedRoom("dicebound-lss-" + Guid.NewGuid().ToString("N"), null, name);
        ConnectRoom(_creating);
    }

    internal void ConnectSavedRoom(LssSavedRoom room)
    {
        SynchronizeLobby();
        if (room == null || !SavedRooms.Any(saved => saved.ExternalId == room.ExternalId)) return;
        ConnectRoom(room);
    }

    private void ConnectRoom(LssSavedRoom selected)
    {
        if (Connected || !CanConnect || Busy) return;
        string lobby = _lobbyId;
        Run("Подключаем комнату LSS…", async token =>
        {
            _credentials = LssCredentialStore.Open("lss.room:" + selected.ExternalId);
            JObject saved = _credentials.Load();
            if ((string)saved?["room_id"] != selected.RoomId)
                saved = null;

            if (saved == null) Status = "Подтвердите доступ в браузере.";
            JObject session = saved ?? await LssCharacterApi.Authorize(selected.ExternalId, selected.Name, selected.RoomId, token);
            token.ThrowIfCancellationRequested();
            if (lobby != ActiveLobbyId) { SynchronizeLobby(); return; }

            string room = (string)session["room_id"];
            string access = (string)session["access_token"];
            string refresh = (string)session["refresh_token"];
            string code = (string)session["room_code"];
            string scopes = (string)session["scope"] ?? "";
            int expires = (int?)session["expires_in"] ?? 0;
            if (string.IsNullOrWhiteSpace(room) || string.IsNullOrWhiteSpace(access) ||
                string.IsNullOrWhiteSpace(code) || string.IsNullOrEmpty(refresh) ||
                (!string.IsNullOrEmpty(selected.RoomId) && room != selected.RoomId) ||
                !scopes.Split(' ').Contains("room:read") || (saved == null && expires <= 0))
                throw new LssException("LSS не выдал доступ к выбранной комнате.");

            string refreshId = (string)saved?["refresh_id"];
            DateTimeOffset expiry = saved == null ? DateTimeOffset.UtcNow.AddSeconds(expires)
                : DateTimeOffset.FromUnixTimeSeconds((long?)saved["expires_at"] ?? 0);
            var entry = new LssSavedRoom(selected.ExternalId, room, selected.Name);
            RememberRoom(entry);
            if (_creating?.ExternalId == selected.ExternalId) _creating = null;
            if (saved == null)
                _credentials.Save(CredentialRecord(room, code, access, refresh, scopes, expiry, null));

            var pending = _credentials.LoadPending();
            if ((string)pending?["room"] == room && Guid.TryParse((string)pending?["id"], out _) &&
                !string.IsNullOrEmpty((string)pending["character"]))
            {
                _pending[room] = new PendingCommand(room, (string)pending["character"], (string)pending["action"],
                    (string)pending["before"], (string)pending["id"]);
                LastCommand = _pending[room].Label + " · ожидаем квитанцию";
            }
            StartRoomWork();
            _room = room;
            _access = access;
            _refreshToken = refresh;
            _refreshId = refreshId;
            _scopes = scopes;
            RoomCode = code;
            RoomName = entry.Name;
            _expiry = expiry;
            Status = _roomListWritable ? "Комната подключена." : "Комната подключена. Не удалось сохранить её в списке Windows.";
            if (NeedsRenewal) await EnsureAccess(token);
            else StartEvents();
        });
    }

    private bool _roomListWritable = true;

    private void RememberRoom(LssSavedRoom room)
    {
        try
        {
            SavedRooms = LssRoomDirectory.Remember(room);
            _roomListWritable = true;
        }
        catch (Exception error) when (IsRoomStorageError(error))
        {
            SavedRooms = new[] { room }.Concat(SavedRooms.Where(saved => saved.ExternalId != room.ExternalId)).ToArray();
            _roomListWritable = false;
        }
    }


    internal void RefreshRoster()
    {
        if (!Connected) return;
        Run("Читаем состав комнаты…", async token =>
        {
            int revision = _rosterRevision;
            var roster = await Request("/characters", token);
            if (revision == _rosterRevision)
                ApplyRoster(roster["characters"] as JArray
                    ?? throw new LssException("LSS вернул состав комнаты в неожиданном формате."));
            if (string.IsNullOrEmpty(CharacterId))
            {
                Status = "В комнате пока нет персонажей.";
                return;
            }
            ShowSheet(await Request(CharacterRoute, token));
        });
    }

    internal void Select(string id)
    {
        if (!Host || !Connected || HasPending ||
            Characters?.Any(c => (string)c["characterId"] == id) != true) return;
        _operation?.Cancel();
        _operation = null;
        CharacterId = id;
        Sheet = null;
        ReadSheet();
    }

    internal void ReadSheet()
    {
        if (!Connected) return;
        if (HasPending)
        {
            var pending = _pending[_room];
            Run("Проверяем исходную команду…", token => Confirm(pending, token));
        }
        else if (!string.IsNullOrEmpty(CharacterId))
        {
            Run("Читаем лист…", async token => ShowSheet(await Request(CharacterRoute, token)));
        }
    }

    internal bool CanCommand(string action) => CanCommand(CharacterId, action);

    private bool CanCommand(string character, string action, bool inOperation = false) =>
        Host && Connected && HasCommandScope && (inOperation || !Busy) && !HasPending &&
        DateTimeOffset.UtcNow >= _retryAt && character != null && _sheets.TryGetValue(character, out var sheet) &&
        (string)sheet["freshness"] == "current" && sheet["snapshot"] is JObject &&
        (sheet["actions"] as JArray)?.Values<string>().Contains(action) == true;

    internal void ChangeHp(string action)
    {
        if (action == Damage || action == Heal)
            SubmitAction(CharacterId, action, null, 1);
    }

    internal void SubmitAction(string character, string action, string field, int value, Func<bool> allowed = null, Action<string> onResult = null)
    {
        if (!CanCommand(character, action) || !LssSheetActions.IsSupported(action)) { onResult?.Invoke("Команда недоступна"); return; }
        Run("Отправляем команду…", async token =>
        {
            try { await EnsureAccess(token); }
            catch
            {
                onResult?.Invoke("Не удалось отправить команду в LSS.");
                throw;
            }
            token.ThrowIfCancellationRequested();
            if ((allowed != null && !allowed()) || !CanCommand(character, action, inOperation: true)) { onResult?.Invoke("Цель больше недоступна"); return; }
            var snapshot = (JObject)_sheets[character]["snapshot"];
            var requestAction = LssSheetActions.Create(action, field, value, snapshot);
            if (requestAction == null)
            {
                Status = "Действие недоступно для этого листа.";
                onResult?.Invoke(Status);
                return;
            }
            bool health = action == Damage || action == Heal || action == LssSheetActions.Temporary;
            var pending = new PendingCommand(_room, character, action, health ? Hp(snapshot["hp"]) : null) { OnResult = onResult };
            try
            {
                _credentials.SavePending(new JObject
                {
                    
                ["room"] = _room,
                ["character"] = character,
                ["action"] = action,
                ["before"] = pending.Before,
                ["id"] = pending.Id

                });
            }
            catch
            {
                onResult?.Invoke("Не удалось сохранить команду.");
                throw;
            }
            _pending.Add(_room, pending);
            LastCommand = pending.Label + " · ожидаем квитанцию";
            var body = new JObject
            {
                ["requestId"] = pending.Id,
                ["action"] = requestAction
            };
            try
            {
                var result = await Request(pending.Route, token, body);
                if (IsFinalReceipt(result) && pending.Receipt == null) pending.Receipt = result;
            }
            catch (LssException error) when (error.Status == 400 || error.Status == 401 ||
                error.Status == 403 || error.Status == 422 || error.Status == 429)
            {
                _credentials.ClearPending();
                _pending.Remove(pending.Room);
                LastCommand = pending.Label + " · отклонено";
                pending.OnResult?.Invoke("LSS отклонил команду");
                throw;
            }
            catch (Exception error) when (!token.IsCancellationRequested &&
                (error is TaskCanceledException || error is System.Net.Http.HttpRequestException ||
                 error is Newtonsoft.Json.JsonException || error is LssException))
            {
                // A missing POST response is ambiguous. Read the original request rather than posting again.
            }
            await Confirm(pending, token);
        });
    }

    private async Task Confirm(PendingCommand pending, CancellationToken token)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(100);
        string phase = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            JObject receipt = pending.Receipt;
            if (receipt == null)
            {
                try { receipt = await Request(pending.Route + "/" + pending.Id, token); }
                catch (LssException error) when (error.Status == 404) { }
                receipt = pending.Receipt ?? receipt;
            }

            phase = (string)receipt?["phase"];
            if (phase == "saved" || phase == "unchanged" || phase == "rejected")
            {
                pending.Receipt = receipt;
                JObject sheet = await Request(Route(pending.Character), token);
                if (phase != "saved" || ((string)sheet["freshness"] == "current" &&
                    sheet["snapshot"] is JObject && AtLeast(sheet["snapshotVersion"], receipt["serverVersion"])))
                {
                    StoreSheet(sheet, updateStatus: CharacterId == pending.Character);
                    _credentials.ClearPending();
                    _pending.Remove(pending.Room);
                    LastCommand = phase switch
                    {
                        "rejected" => pending.Label + " · отклонено (" +
                            ((string)receipt["code"] ?? (string)receipt["reason"] ?? "откройте редактируемый лист") + ")",
                        "unchanged" => pending.Label + " · без изменения",
                        _ => pending.Label + " · сохранено" + (pending.Before == null ? "" : " · " + pending.Before + " → " +
                            Hp(receipt["result"] ?? sheet["snapshot"]?["hp"]))
                    };
                    pending.OnResult?.Invoke(phase == "saved" ? "Сохранено в LSS" : phase == "unchanged" ? "Без изменения" : "LSS отклонил команду");
                    return;
                }
            }

            if (phase == null || phase == "unknown") break;
            pending.Receipt = phase == "saved" ? receipt : null;
            Status = phase == "saved" ? "Ждём актуальный снимок…" : "Ждём подтверждение открытого листа…";
            await Task.Delay(1500, token);
        }

        JObject latest = await Request(Route(pending.Character), token);
        StoreSheet(latest, updateStatus: CharacterId == pending.Character);
        LastCommand = pending.Label + " · результат не подтверждён";
        pending.OnResult?.Invoke("Результат не подтверждён. Сверьте квитанцию.");
        Status = "Проверьте HP в листе и нажмите «Проверить отправленную команду» для проверки той же команды.";
    }

    private static bool AtLeast(JToken snapshot, JToken saved) =>
        DateTimeOffset.TryParse((string)snapshot, CultureInfo.InvariantCulture, DateTimeStyles.None, out var current) &&
        DateTimeOffset.TryParse((string)saved, CultureInfo.InvariantCulture, DateTimeStyles.None, out var required) &&
        current >= required;

    internal static string Value(JToken value) => value == null || value.Type == JTokenType.Null
        ? "нет данных" : value.ToString();
    internal static string Hp(JToken hp)
    {
        var values = hp as JObject;
        return $"{Value(values?["current"])} / {Value(values?["max"])} (врем. {Value(values?["temp"])})";
    }

    private void ShowSheet(JObject sheet) => StoreSheet(sheet, updateStatus: true);

    private bool HasCommandScope => _scopes?.Split(' ').Contains("room:command") == true;
    private bool NeedsRenewal => _refreshId != null || DateTimeOffset.UtcNow.AddSeconds(25) >= _expiry;

    private static JObject CredentialRecord(string room, string code, string access, string refresh,
        string scopes, DateTimeOffset expiry, string refreshId) => new JObject
    {
        ["room_id"] = room,
        ["room_code"] = code,
        ["access_token"] = access,
        ["refresh_token"] = refresh,
        ["scope"] = scopes,
        ["expires_at"] = expiry.ToUnixTimeSeconds(),
        ["refresh_id"] = refreshId
    };

    private async Task EnsureAccess(CancellationToken token)
    {
        if (!NeedsRenewal) return;
        if (DateTimeOffset.UtcNow < _renewAfter)
            throw new LssException("Обновление доступа LSS будет повторено после паузы.");
        _refreshId ??= Guid.NewGuid().ToString();
        try
        {
            _credentials.Save(CredentialRecord(_room, RoomCode, _access, _refreshToken, _scopes, _expiry, _refreshId));
            JObject result = await LssCharacterApi.RenewAccess(_refreshToken, _refreshId, token);
            token.ThrowIfCancellationRequested();
            string access = (string)result["access_token"];
            string refresh = (string)result["refresh_token"];
            int expires = (int?)result["expires_in"] ?? 0;
            string scopes = (string)result["scope"] ?? "";
            if (string.IsNullOrEmpty(access) || string.IsNullOrEmpty(refresh) || expires <= 0 ||
                (string)result["room_id"] != _room || !scopes.Split(' ').Contains("room:read"))
                throw new LssException("LSS вернул неверные данные при обновлении доступа.", 401);
            DateTimeOffset expiry = DateTimeOffset.UtcNow.AddSeconds(expires);
            _credentials.Save(CredentialRecord(_room, RoomCode, access, refresh, scopes, expiry, null));
            _access = access;
            _refreshToken = refresh;
            _scopes = scopes;
            _expiry = expiry;
            _refreshId = null;
            _renewAfter = default;
            StopEvents();
            StartEvents();
            Status = "Доступ LSS обновлён.";
        }
        catch (LssException error) when (error.Status == 400 || error.Status == 401 || error.Status == 403)
        {
            throw new LssException("Доступ к комнате LSS истёк или отозван. Подключитесь снова.", 401);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            TimeSpan wait = error is LssException lss && lss.Wait > TimeSpan.FromSeconds(5)
                ? lss.Wait.Value : TimeSpan.FromSeconds(5);
            _renewAfter = DateTimeOffset.UtcNow + wait;
            throw;
        }
    }

    private async Task<JObject> Request(string route, CancellationToken token, JObject body = null)
    {
        await EnsureAccess(token);
        JObject result;
        try { result = await LssCharacterApi.RoomRequest(_room, _access, route, body, token); }
        catch (LssException error) when (error.Status == 401 && body == null)
        {
            token.ThrowIfCancellationRequested();
            _expiry = DateTimeOffset.UtcNow;
            await EnsureAccess(token);
            result = await LssCharacterApi.RoomRequest(_room, _access, route, null, token);
        }
        token.ThrowIfCancellationRequested();
        return result;
    }

    private async void Run(string status, Func<CancellationToken, Task> work)
    {
        if (!Host || Busy || DateTimeOffset.UtcNow < _retryAt) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        Status = status;
        try { await work(operation.Token); }
        catch (Exception error)
        {
            if (operation.IsCancellationRequested) return;
            if (!Connected && _credentials != null) CloseConnection();
            if (error is LssException lss)
            {
                if (lss.Status == 401) CloseConnection(forget: true);
                if (lss.Status == 429) _retryAt = DateTimeOffset.UtcNow + (lss.Wait ?? TimeSpan.FromSeconds(5));
                Status = lss.Message;
            }
            else
            {
                Status = error is System.Net.Http.HttpRequestException || error is TaskCanceledException
                    ? "LSS недоступен. Проверьте сеть и повторите чтение."
                    : "Не удалось выполнить операцию LSS.";
            }
            if (HasPending)
            {
                LastCommand = _pending[_room].Label + " · проверьте исходную команду повторным чтением";
                _pending[_room].OnResult?.Invoke("Результат не подтверждён. Сверьте квитанцию.");
            }
        }
        finally
        {
            if (_operation == operation) _operation = null;
        }
    }

    private sealed class PendingCommand
    {
        internal readonly string Room, Character, Label, Before, Id;
        internal string Route => LssPrototypeSession.Route(Character) + "/commands";
        internal JObject Receipt;
        internal Action<string> OnResult;

        internal PendingCommand(string room, string character, string action, string before, string id = null)
        {
            Room = room;
            Id = id ?? Guid.NewGuid().ToString();
            Character = character;
            Label = LssSheetActions.Label(action);
            Before = before;
        }
    }
}
#endif
