using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

internal sealed class LssPlayerNetwork : MonoBehaviour
{
    private const string ChallengeMessage = "LssIdentityChallengeV1";
    private const string ProofMessage = "LssIdentityProofV1";
    private const string SheetMessage = "LssPrivateSheetV1";
    private const string IntentMessage = "LssSheetIntentV1";
    private const string CastMessage = "LssSpellIntentV1";
    private const int MaxSheetSize = 48000;

    internal static LssPlayerNetwork Instance { get; private set; }
    internal JObject PlayerSheet { get; private set; }
    internal string PlayerStatus { get; private set; }
    private CustomMessagingManager _messaging;
    private NetworkManager _network;
    private float _nextUpdate;
#if UNITY_WEBGL && !UNITY_EDITOR
    private int _webProof;
    private float _webProofDeadline;
#endif
    private readonly Dictionary<ulong, (string Challenge, float Until)> _challenges = new();
    private readonly Dictionary<ulong, string> _profiles = new();
    private readonly Dictionary<ulong, string> _sentViews = new();

    internal IEnumerable<ulong> VerifiedPlayers => _profiles.Keys;
    internal string Profile(ulong player) => _profiles.TryGetValue(player, out string profile) ? profile : null;

    private void Awake() => Instance = this;

    private void OnDestroy()
    {
        Bind(null, null);
        if (Instance == this) Instance = null;
    }

    private void Update()
    {
        var network = NetworkManager.Singleton;
        Bind(network, network != null && network.IsListening ? network.CustomMessagingManager : null);
#if UNITY_WEBGL && !UNITY_EDITOR
        PollWebProof();
#endif
        if (_messaging == null || !_network.IsHost || Time.unscaledTime < _nextUpdate) return;
        _nextUpdate = Time.unscaledTime + 0.5f;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        var session = DmPanelUI.Instance?.LssSession;
        bool active = session != null && session.Connected;
        if (!active && _sentViews.Count == 0) return;
        foreach (ulong client in _profiles.Keys.Concat(_challenges.Keys).Concat(_sentViews.Keys).Distinct().ToArray())
        {
            if (_network.ConnectedClients.ContainsKey(client)) continue;
            _profiles.Remove(client);
            _challenges.Remove(client);
            _sentViews.Remove(client);
        }
        foreach (ulong client in _network.ConnectedClientsIds)
        {
            if (client == _network.LocalClientId || PlayerRegistry.Instance?.IsRegisteredPlayer(client) != true) continue;
            string profile = Profile(client);
            if (active && profile == null &&
                (!_challenges.TryGetValue(client, out var issued) || Time.unscaledTime >= issued.Until))
            {
                string challenge = LssPlayerIdentity.CreateChallenge();
                _challenges[client] = (challenge, Time.unscaledTime + 20);
                Send(ChallengeMessage, client, challenge, "", 128);
            }
            string payload = active && profile != null ? session.PlayerView(client, profile) : "";
            if (System.Text.Encoding.Unicode.GetByteCount(payload) > MaxSheetSize - 100)
            {
                var compact = JObject.Parse(payload);
                (compact["snapshot"] as JObject)?.Remove("avatar");
                payload = compact.ToString(Newtonsoft.Json.Formatting.None);
                if (System.Text.Encoding.Unicode.GetByteCount(payload) > MaxSheetSize - 100)
                {
                    // A large sheet must not block switching characters or linking another token.
                    compact.Remove("snapshot");
                    compact.Remove("actions");
                    compact["status"] = "Лист превышает предел передачи. Откройте оригинал LSS.";
                    payload = compact.ToString(Newtonsoft.Json.Formatting.None);
                    if (System.Text.Encoding.Unicode.GetByteCount(payload) > MaxSheetSize - 100)
                        payload = "{\"status\":\"Список персонажей превышает предел передачи.\"}";
                }
            }
            if (_sentViews.TryGetValue(client, out string previous) ? previous == payload : payload.Length == 0) continue;
            Send(SheetMessage, client, payload, "", MaxSheetSize);
            _sentViews[client] = payload;
        }
#endif
    }

    private void Bind(NetworkManager network, CustomMessagingManager messaging)
    {
        if (_network == network && ReferenceEquals(_messaging, messaging)) return;
        if (_messaging != null)
        {
            _messaging.UnregisterNamedMessageHandler(ChallengeMessage);
            _messaging.UnregisterNamedMessageHandler(ProofMessage);
            _messaging.UnregisterNamedMessageHandler(SheetMessage);
            _messaging.UnregisterNamedMessageHandler(IntentMessage);
            _messaging.UnregisterNamedMessageHandler(CastMessage);
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        CancelWebProof();
#endif
        _network = network;
        _messaging = messaging;
        _profiles.Clear();
        _challenges.Clear();
        _sentViews.Clear();
        PlayerSheet = null;
        PlayerStatus = null;
        if (_messaging == null) return;
        _messaging.RegisterNamedMessageHandler(ChallengeMessage, ReceiveChallenge);
        _messaging.RegisterNamedMessageHandler(ProofMessage, ReceiveProof);
        _messaging.RegisterNamedMessageHandler(SheetMessage, ReceiveSheet);
        _messaging.RegisterNamedMessageHandler(IntentMessage, ReceiveIntent);
        _messaging.RegisterNamedMessageHandler(CastMessage, ReceiveCast);
    }

    private bool FromHost(ulong sender) => _network != null && !_network.IsServer &&
        sender == NetworkManager.ServerClientId;

    private bool FromPlayer(ulong sender) => _network != null && _network.IsHost &&
        sender != NetworkManager.ServerClientId && _network.ConnectedClients.ContainsKey(sender);

    private void ReceiveChallenge(ulong sender, FastBufferReader reader)
    {
        if (!FromHost(sender) || !ReadPair(ref reader, 128, out var challenge, out _)) return;
#if UNITY_WEBGL && !UNITY_EDITOR
        CancelWebProof();
        _webProof = DiceboundLssStartProof(challenge);
        _webProofDeadline = Time.unscaledTime + 18;
        if (_webProof == 0) PlayerStatus = "Для подтверждения профиля нужен HTTPS и Web Crypto.";
#else
        if (LssPlayerIdentity.TrySign(challenge, out var key, out var signature))
            Send(ProofMessage, sender, key, signature, 1600);
        else
            PlayerStatus = "Не удалось создать или прочитать профиль Dicebound. Повторим подключение автоматически.";
#endif
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    private void PollWebProof()
    {
        if (_webProof == 0) return;
        if (Time.unscaledTime >= _webProofDeadline || _messaging == null)
        {
            CancelWebProof();
            return;
        }
        IntPtr pointer = DiceboundLssTakeProof(_webProof);
        if (pointer == IntPtr.Zero) return;
        _webProof = 0;
        string result;
        try { result = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(pointer); }
        finally { DiceboundLssFreeProof(pointer); }
        int split = result.IndexOf(':');
        if (split > 0) Send(ProofMessage, NetworkManager.ServerClientId, result.Substring(0, split),
            result.Substring(split + 1), 1600);
        else PlayerStatus = "Браузер не смог сохранить профиль Dicebound.";
    }

    private void CancelWebProof()
    {
        if (_webProof == 0) return;
        DiceboundLssCancelProof(_webProof);
        _webProof = 0;
    }

    [System.Runtime.InteropServices.DllImport("__Internal")] private static extern int DiceboundLssStartProof(string challenge);
    [System.Runtime.InteropServices.DllImport("__Internal")] private static extern IntPtr DiceboundLssTakeProof(int ticket);
    [System.Runtime.InteropServices.DllImport("__Internal")] private static extern void DiceboundLssCancelProof(int ticket);
    [System.Runtime.InteropServices.DllImport("__Internal")] private static extern void DiceboundLssFreeProof(IntPtr pointer);
#endif

    private void ReceiveProof(ulong sender, FastBufferReader reader)
    {
        if (!FromPlayer(sender) || !_challenges.TryGetValue(sender, out var issued) ||
            issued.Challenge.Length != 44 || Time.unscaledTime > issued.Until || !ReadPair(ref reader, 1600, out var key, out var signature)) return;
        _challenges.Remove(sender);
        string profile = LssPlayerIdentity.Verify(issued.Challenge, key, signature);
        if (profile != null && !_profiles.Values.Contains(profile))
            _profiles[sender] = profile;
        else
            _challenges[sender] = ("", Time.unscaledTime + 20);
    }

    private void ReceiveSheet(ulong sender, FastBufferReader reader)
    {
        if (!FromHost(sender) || !ReadPair(ref reader, MaxSheetSize, out var json, out _)) return;
        try
        {
            PlayerSheet = string.IsNullOrEmpty(json) ? null : JObject.Parse(json);
            PlayerStatus = (string)PlayerSheet?["status"];
        }
        catch (Newtonsoft.Json.JsonException) { }
    }

    internal void Act(string action, string id, int value, string sheetKey = null)
    {
        if (_messaging == null || _network.IsServer || PlayerSheet == null) return;
        if (action != "link.bind")
        {
            if (sheetKey?.Length != 32) return;
            id = sheetKey + "|" + id;
        }
        if (action.Length + (id?.Length ?? 0) > 370) return;
        Send(IntentMessage, NetworkManager.ServerClientId, action, id ?? "", 768, value);
    }

    private void ReceiveIntent(ulong sender, FastBufferReader reader)
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (!FromPlayer(sender) || Profile(sender) is not string profile ||
            !ReadPair(ref reader, 768, out var action, out var id)) return;
        try
        {
            reader.ReadValueSafe(out int value);
            DmPanelUI.Instance?.LssSession?.AcceptPlayerIntent(sender, profile, action, id, value);
        }
        catch (OverflowException) { }
#endif
    }

    internal void Cast(string id, string template, int level, Vector2Int cell, string sheetKey)
    {
        string scene = (string)PlayerSheet?["sceneId"];
        if (sheetKey?.Length != 32 || _messaging == null || _network.IsServer || string.IsNullOrEmpty(scene) ||
            string.IsNullOrEmpty(id) || id.Length > 128 || (template?.Length ?? 0) > 40) return;
        using var writer = new FastBufferWriter(1024, Allocator.Temp);
        writer.WriteValueSafe(id);
        writer.WriteValueSafe(template ?? "");
        writer.WriteValueSafe(scene);
        writer.WriteValueSafe(sheetKey);
        writer.WriteValueSafe(level);
        writer.WriteValueSafe(cell.x);
        writer.WriteValueSafe(cell.y);
        _messaging.SendNamedMessage(CastMessage, NetworkManager.ServerClientId, writer,
            NetworkDelivery.ReliableFragmentedSequenced);
    }

    private void ReceiveCast(ulong sender, FastBufferReader reader)
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        if (!FromPlayer(sender) || Profile(sender) is not string profile ||
            !ReadPair(ref reader, 1024, out var id, out var template)) return;
        try
        {
            if (!ReadBoundedString(ref reader, out string scene) || !ReadBoundedString(ref reader, out string sheetKey)) return;
            reader.ReadValueSafe(out int level);
            reader.ReadValueSafe(out int x);
            reader.ReadValueSafe(out int y);
            if (scene == LssPrototypeSession.TableStamp)
                DmPanelUI.Instance?.LssSession?.ProposeSpell(sender, profile, id, template, level, new Vector2Int(x, y), sheetKey);
        }
        catch (OverflowException) { }
#endif
    }

    private static bool ReadPair(ref FastBufferReader reader, int limit, out string first, out string second)
    {
        first = second = null;
        if (reader.Length > limit) return false;
        try
        {
            return ReadBoundedString(ref reader, out first) && ReadBoundedString(ref reader, out second);
        }
        catch (OverflowException) { return false; }
    }

    private static bool ReadBoundedString(ref FastBufferReader reader, out string value)
    {
        value = null;
        if (reader.Length - reader.Position < sizeof(int)) return false;
        int position = reader.Position;
        reader.ReadValueSafe(out int characters);
        if (characters < 0 || characters > (reader.Length - reader.Position) / sizeof(char)) return false;
        reader.Seek(position);
        reader.ReadValueSafe(out value);
        return true;
    }

    private void Send(string message, ulong recipient, string first, string second, int limit, int? number = null)
    {
        using var writer = new FastBufferWriter(limit, Allocator.Temp);
        writer.WriteValueSafe(first);
        writer.WriteValueSafe(second);
        if (number.HasValue) writer.WriteValueSafe(number.Value);
        _messaging.SendNamedMessage(message, recipient, writer, NetworkDelivery.ReliableFragmentedSequenced);
    }
}
