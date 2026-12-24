#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

internal sealed class LssSavedRoom
{
    internal string ExternalId { get; }
    internal string RoomId { get; }
    internal string Name { get; }

    internal LssSavedRoom(string externalId, string roomId, string name)
    {
        ExternalId = externalId;
        RoomId = roomId;
        Name = name;
    }
}

internal static class LssRoomDirectory
{
    private const string DirectoryKey = "lss.room-directory.v1";

    internal static bool IsValidName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 128 && !name.Any(char.IsControl);

    internal static IReadOnlyList<LssSavedRoom> Load()
    {
        using var store = LssCredentialStore.Open(DirectoryKey);
        return Read(store.Load());
    }

    internal static IReadOnlyList<LssSavedRoom> Remember(LssSavedRoom room)
    {
        using var store = LssCredentialStore.Open(DirectoryKey);
        var rooms = Read(store.Load());
        rooms.RemoveAll(existing => existing.ExternalId == room.ExternalId);
        rooms.Insert(0, room);
        var entries = new JArray(rooms.Select(item => new JObject
        {
            ["externalId"] = item.ExternalId,
            ["roomId"] = item.RoomId,
            ["name"] = item.Name
        }));
        store.Save(new JObject { ["rooms"] = entries });
        return rooms;
    }

    private static List<LssSavedRoom> Read(JObject directory)
    {
        var rooms = new List<LssSavedRoom>();
        if (directory?["rooms"] is not JArray entries) return rooms;
        var seen = new HashSet<string>();
        foreach (var item in entries.OfType<JObject>())
        {
            string externalId = (string)item["externalId"];
            string roomId = (string)item["roomId"];
            string name = (string)item["name"];
            if (string.IsNullOrWhiteSpace(externalId) || externalId.Length > 128 ||
                string.IsNullOrWhiteSpace(roomId) || !IsValidName(name) || !seen.Add(externalId)) continue;
            rooms.Add(new LssSavedRoom(externalId, roomId, name));
        }
        return rooms;
    }
}
#endif
