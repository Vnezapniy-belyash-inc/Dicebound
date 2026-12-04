using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

// The host settles a spin and its reward in one saved profile before sending the receipt.
public sealed class MimicChestSession : MonoBehaviour
{
    [Serializable]
    internal sealed class Receipt
    {
        public int[] cells;
        public int[] lengths;
        public int payout, before, captured, bonusTotal, reward = -1, shards, rarity;
        public bool startedBonus, free, endedBonus;

        internal int[,] Grid()
        {
            // JsonUtility can materialize a missing receipt with an empty cells array.
            if (cells == null || cells.Length != MimicChestRules.Rows * MimicChestRules.Columns)
                return null;

            var grid = new int[MimicChestRules.Rows, MimicChestRules.Columns];
            for (int row = 0; row < MimicChestRules.Rows; row++)
                for (int column = 0; column < MimicChestRules.Columns; column++)
                {
                    int symbol = cells[row * MimicChestRules.Columns + column];
                    if ((uint)symbol >= (uint)MimicChestRules.SymbolNames.Length) return null;
                    grid[row, column] = symbol;
                }
            return grid;
        }
    }

    [Serializable]
    internal sealed class Profile
    {
        public int balance = MimicChestRules.StartingBalance;
        public int equipped, shards, remaining, captured, bonusTotal, revision;
        public int rulesVersion;
        public int redemptionCount, redeemedSkin, moneyCodeCount;
        public List<int> unlocked = new() { 0 };
        public Receipt receipt;
        public string request;
    }

    private const int MoneyCodeAction = -1, MoneyCodeAmount = 100;
    private int _sentMoneyCodes;

    public static MimicChestSession Instance;
    internal event Action<Receipt> Rolled;
    internal event Action ProfileChanged;
    internal event Action SpinRejected;
    public readonly Dictionary<ulong, int> Balances = new();
    public readonly Dictionary<ulong, int> Skins = new();
    readonly Dictionary<string, Profile> accounts = new();
    NetworkManager network;
    CustomMessagingManager messaging;
    float nextSync;
    string pending;
    int pendingRevision;
    readonly System.Random random = new();
    const string Request = "Mimic.V2.Request", State = "Mimic.V2.State", Result = "Mimic.V2.Result";
    internal Profile LocalProfile { get; private set; }
    public int Balance => LocalProfile?.balance ?? 0;
    public bool IsMaster => network != null && network.IsServer;
    internal bool CanSpin => LocalProfile is { } profile &&
        (profile.remaining > 0 || profile.balance >= MimicChestRules.SpinCost);

    void Awake() => Instance = this;

    void Update()
    {
        var current = NetworkManager.Singleton;
        if (current == null || !current.IsListening)
        {
            Unbind();
            return;
        }
        if (network != current || messaging != current.CustomMessagingManager)
        {
            Unbind();
            network = current;
            messaging = current.CustomMessagingManager;
            if (messaging == null) return;
            messaging.RegisterNamedMessageHandler(Request, OnRequest);
            messaging.RegisterNamedMessageHandler(State, OnState);
            messaging.RegisterNamedMessageHandler(Result, OnResult);
        }
        if (!IsMaster || Time.unscaledTime < nextSync) return;
        nextSync = Time.unscaledTime + 1;
        Sync();
    }

    void Unbind()
    {
        if (network == null && messaging == null && LocalProfile == null) return;
        if (messaging != null)
        {
            messaging.UnregisterNamedMessageHandler(Request);
            messaging.UnregisterNamedMessageHandler(State);
            messaging.UnregisterNamedMessageHandler(Result);
        }
        messaging = null;
        network = null;
        pending = null;
        LocalProfile = null;
        _sentMoneyCodes = 0;
        Balances.Clear();
        Skins.Clear();
        ProfileChanged?.Invoke();
    }

    void OnDestroy()
    {
        Unbind();
        if (Instance == this) Instance = null;
    }

    string Key(ulong id) => PlayerColors.GetNickname(id);

    Profile GetProfile(ulong id)
    {
        string key = Key(id);
        if (string.IsNullOrEmpty(key)) return null;
        if (accounts.TryGetValue(key, out var profile)) return profile;
        string json = PlayerPrefs.GetString("Mimic.Profile." + key);
        if (json.Length > 0) profile = JsonUtility.FromJson<Profile>(json);
        if (profile == null)
        {
            int legacy = Mathf.Clamp(PlayerPrefs.GetInt("Mimic.Skin." + key), 0, 4);
            profile = new Profile
            {
                balance = Mathf.Clamp(PlayerPrefs.GetInt("Mimic.Balance." + key,
                    MimicChestRules.StartingBalance), 0, 1000000000),
                equipped = legacy
            };
            if (legacy != 0) profile.unlocked.Add(legacy);
        }
        if (UpgradeProfile(profile)) Save(id, profile);
        accounts.Add(key, profile);
        return profile;
    }

    internal static bool UpgradeProfile(Profile profile)
    {
        if (profile.rulesVersion >= 2) return false;
        if (profile.rulesVersion < 1)
        {
            profile.captured = MimicChestRules.MigrateCaptured(profile.captured);
            if (profile.remaining > 0) profile.remaining += MimicChestRules.FreeSpins - 8;
            if (profile.receipt != null)
            {
                profile.receipt.before = MimicChestRules.MigrateCaptured(profile.receipt.before);
                profile.receipt.captured = MimicChestRules.MigrateCaptured(profile.receipt.captured);
            }
        }

        profile.balance = MimicChestRules.StartingBalance;
        profile.rulesVersion = 2;
        return true;
    }

    void Save(ulong id, Profile profile)
    {
        PlayerPrefs.SetString("Mimic.Profile." + Key(id), JsonUtility.ToJson(profile));
        PlayerPrefs.Save();
    }

    public void Grant(ulong id, int amount)
    {
        if (!IsMaster || amount <= 0 || amount > 100000 || !network.ConnectedClients.ContainsKey(id)) return;
        var profile = GetProfile(id);
        if (profile == null) return;
        profile.balance = (int)Math.Min(1000000000L, (long)profile.balance + amount);
        Save(id, profile);
        Sync(id);
    }

    public bool Spin()
    {
        if (messaging == null || LocalProfile == null || (pending == null && !CanSpin)) return false;
        if (pending == null)
        {
            pending = Guid.NewGuid().ToString("N");
            pendingRevision = LocalProfile.revision;
        }
        Send(0, pending, pendingRevision);
        return true;
    }

    internal void RedeemMoneyCode()
    {
        if (messaging == null || LocalProfile == null) return;
        _sentMoneyCodes = Math.Max(_sentMoneyCodes, LocalProfile.moneyCodeCount) + 1;
        Send(MoneyCodeAction, string.Empty, _sentMoneyCodes);
    }

    private static void AnnounceMoneyCode() =>
        DiceUI.Instance?.ShowToolNotice($"+{MoneyCodeAmount} жетонов", TableNoticeKind.Success);

    internal void RedeemRandomSkin(int rarity)
    {
        if (messaging != null && LocalProfile != null && rarity is >= 1 and <= 3)
            Send(rarity, string.Empty, LocalProfile.revision);
    }

    internal bool HasUnlockedSkin(ulong clientId, int skinId) =>
        skinId == 0 || (IsMaster && GetProfile(clientId)?.unlocked.Contains(skinId) == true);

    private int DrawLockedSkin(Profile profile, int rarity)
    {
        var pool = new List<int>();
        foreach (var skin in MimicChestSkins.All)
            if (skin.rarity == rarity && !profile.unlocked.Contains(skin.id)) pool.Add(skin.id);
        return pool.Count > 0 ? pool[random.Next(pool.Count)] : -1;
    }

    internal bool TryRedeem(Profile profile, int rarity, int revision)
    {
        if (rarity is < 1 or > 3 || revision != profile.revision) return false;
        int price = MimicChestSkins.Price(rarity);
        if (profile.shards < price) return false;
        int skinId = DrawLockedSkin(profile, rarity);
        if (skinId < 0) return false;
        profile.shards -= price;
        profile.unlocked.Add(skinId);
        profile.redeemedSkin = skinId;
        profile.redemptionCount++;
        profile.revision++;
        return true;
    }

    void Send(int action, string request, int revision)
    {
        if (IsMaster)
        {
            Handle(network.LocalClientId, action, request, revision);
            return;
        }
        using var writer = new FastBufferWriter(96, Allocator.Temp);
        writer.WriteValueSafe(action);
        writer.WriteValueSafe(revision);
        writer.WriteValueSafe(new FixedString64Bytes(request));
        messaging.SendNamedMessage(Request, NetworkManager.ServerClientId, writer);
    }

    void OnRequest(ulong sender, FastBufferReader reader)
    {
        // Netcode has already advanced the reader past the named-message header.
        int payloadLength = reader.Length - reader.Position;
        if (!IsMaster || payloadLength is not (12 or 44)) return;
        reader.ReadValueSafe(out int action);
        reader.ReadValueSafe(out int revision);
        reader.ReadValueSafe(out uint length);
        if (length != payloadLength - 12 || (action == 0 ? length != 32 : length != 0)) return;
        var request = new FixedString64Bytes();
        for (int i = 0; i < length; i++)
        {
            reader.ReadValueSafe(out byte character);
            if (character is not (>= (byte)'0' and <= (byte)'9') and not (>= (byte)'a' and <= (byte)'f')) return;
            request.Append((char)character);
        }
        Handle(sender, action, request.ToString(), revision);
    }

    void Handle(ulong id, int action, string request, int revision)
    {
        if (!IsMaster || !network.ConnectedClients.ContainsKey(id)) return;
        var profile = GetProfile(id);
        if (profile == null)
        {
            if (action == 0) SendResult(id, null);
            return;
        }
        if (action == MoneyCodeAction)
        {
            // The sequence belongs to the sender's wallet and makes repeated delivery idempotent.
            if (revision > profile.moneyCodeCount)
            {
                profile.moneyCodeCount = revision;
                Grant(id, MoneyCodeAmount);
                if (id == network.LocalClientId) AnnounceMoneyCode();
            }
            return;
        }
        if (action > 0)
        {
            if (TryRedeem(profile, action, revision))
            {
                Save(id, profile);
                Sync(id);
            }
            return;
        }
        if (action != 0 || !Guid.TryParseExact(request, "N", out _)) return;
        if (profile.request == request)
        {
            SendResult(id, profile);
            return;
        }
        if (revision != profile.revision || (profile.remaining == 0 && profile.balance < MimicChestRules.SpinCost))
        {
            Sync(id);
            SendResult(id, null);
            return;
        }

        Settle(profile);
        profile.request = request;
        profile.revision++;
        Save(id, profile);
        SendResult(id, profile);
        Sync(id);
    }

    void Settle(Profile profile)
    {
        bool free = profile.remaining > 0;
        var grid = MimicChestRules.Roll(random, free);
        var receipt = new Receipt
        {
            free = free,
            before = profile.captured,
            cells = new int[MimicChestRules.Rows * MimicChestRules.Columns],
            lengths = new int[MimicChestRules.Lines.Length]
        };
        if (free)
        {
            profile.captured = MimicChestRules.CaptureWilds(grid, profile.captured);
            profile.remaining--;
        }
        else
        {
            profile.balance -= MimicChestRules.SpinCost;
            receipt.startedBonus = MimicChestRules.StartsBonus(grid);
            if (receipt.startedBonus) profile.remaining = MimicChestRules.FreeSpins;
        }

        receipt.payout = MimicChestRules.Evaluate(grid, receipt.lengths, free);
        receipt.captured = profile.captured;
        profile.balance = Mathf.Min(1000000000, profile.balance + receipt.payout);
        if (free)
        {
            profile.bonusTotal += receipt.payout;
            receipt.bonusTotal = profile.bonusTotal;
            if (profile.remaining == 0)
            {
                receipt.endedBonus = true;
                receipt.rarity = MimicChestRules.Rarity(profile.bonusTotal);
                receipt.reward = DrawLockedSkin(profile, receipt.rarity);
                if (receipt.reward >= 0)
                    profile.unlocked.Add(receipt.reward);
                else
                {
                    receipt.shards = MimicChestSkins.Shards(receipt.rarity);
                    profile.shards = (int)Math.Min(int.MaxValue, (long)profile.shards + receipt.shards);
                }
                profile.captured = 0;
                profile.bonusTotal = 0;
            }
        }
        for (int row = 0; row < MimicChestRules.Rows; row++)
            for (int column = 0; column < MimicChestRules.Columns; column++)
                receipt.cells[row * MimicChestRules.Columns + column] = grid[row, column];
        profile.receipt = receipt;
    }

    void SendResult(ulong id, Profile profile)
    {
        if (id == network.LocalClientId)
        {
            AcceptResult(profile);
            return;
        }
        SendJson(Result, id, profile == null ? string.Empty : JsonUtility.ToJson(profile));
    }

    void AcceptResult(Profile profile)
    {
        if (profile == null)
        {
            if (pending == null) return;
            pending = null;
            SpinRejected?.Invoke();
            return;
        }
        if (pending != profile.request) return;
        pending = null;
        LocalProfile = profile;
        Rolled?.Invoke(profile.receipt);
        ProfileChanged?.Invoke();
    }

    void OnResult(ulong sender, FastBufferReader reader)
    {
        if (sender != NetworkManager.ServerClientId || IsMaster) return;
        reader.ReadValueSafe(out string json);
        AcceptResult(json.Length == 0 ? null : JsonUtility.FromJson<Profile>(json));
    }

    void SendJson(string channel, ulong id, string json)
    {
        using var writer = new FastBufferWriter(4 + json.Length * 2, Allocator.Temp);
        writer.WriteValueSafe(json);
        messaging.SendNamedMessage(channel, id, writer, NetworkDelivery.ReliableFragmentedSequenced);
    }

    void Sync(ulong? changed = null)
    {
        Balances.Clear();
        Skins.Clear();
        var profiles = new Dictionary<ulong, Profile>();
        foreach (ulong id in network.ConnectedClientsIds)
        {
            var profile = GetProfile(id);
            if (profile == null) continue;
            profiles[id] = profile;
            Balances[id] = profile.balance;
            Skins[id] = profile.equipped;
        }
        profiles.TryGetValue(network.LocalClientId, out var local);
        if (LocalProfile != local || changed == network.LocalClientId)
        {
            LocalProfile = local;
            ProfileChanged?.Invoke();
        }

        var publicSkins = new PublicSkin[profiles.Count];
        int index = 0;
        foreach (var entry in profiles)
            publicSkins[index++] = new PublicSkin { client = entry.Key, skin = entry.Value.equipped };
        foreach (var entry in profiles)
        {
            if (entry.Key == network.LocalClientId) continue;
            SendJson(State, entry.Key, JsonUtility.ToJson(new Snapshot { profile = entry.Value, skins = publicSkins }));
        }
    }

    [Serializable] struct PublicSkin { public ulong client; public int skin; }
    [Serializable] sealed class Snapshot { public Profile profile; public PublicSkin[] skins; }

    void OnState(ulong sender, FastBufferReader reader)
    {
        if (sender != NetworkManager.ServerClientId || IsMaster) return;
        reader.ReadValueSafe(out string json);
        var state = JsonUtility.FromJson<Snapshot>(json);
        Skins.Clear();
        foreach (var skin in state.skins) Skins[skin.client] = skin.skin;
        var previous = LocalProfile;
        LocalProfile = state.profile;
        Balances[network.LocalClientId] = LocalProfile.balance;
        if (previous != null && previous.moneyCodeCount < LocalProfile.moneyCodeCount) AnnounceMoneyCode();
        if (previous == null || previous.revision != LocalProfile.revision ||
            previous.balance != LocalProfile.balance || previous.equipped != LocalProfile.equipped ||
            previous.shards != LocalProfile.shards)
            ProfileChanged?.Invoke();
    }
}
