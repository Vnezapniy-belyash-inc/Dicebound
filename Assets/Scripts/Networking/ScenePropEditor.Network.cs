using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

public sealed partial class ScenePropEditor
{
    private const string DataMessage = "ScenePropsDataV1";
    private const string AckMessage = "ScenePropsAckV1";
    private const string RequestMessage = "ScenePropsRequestV1";
    private const int ChunkSize = 1000;
    private const int BatchSize = 24;
    private const int MaxWireBytes = SceneProps.MaxTotalBytes / 3 * 4 + 128 * 1024;
    private const NetworkDelivery Delivery = NetworkDelivery.ReliableFragmentedSequenced;

    private sealed class ClientTransfer
    {
        public int Revision, Acknowledged, Completed;
        public ScenePropImage[] Images = Array.Empty<ScenePropImage>();
        public Coroutine Job;
    }

    private readonly Dictionary<ulong, ClientTransfer> _clients = new();
    private NetworkManager _network;
    private int _revision, _receivedRevision, _incomingRevision, _receivedBytes;
    private float _nextRequest;
    private byte[] _incoming;

    public bool HasClientCurrentState(ulong client) => _network != null && _network.IsServer &&
        _clients.TryGetValue(client, out var transfer) && transfer.Completed == _revision;

    public float TransferWaitSeconds => 15 + _state.images.Sum(image => (long)image.png.Length) / (48f * 1024);

    private void UpdateNetwork()
    {
        var manager = NetworkManager.Singleton;
        if (_network != null && (_network != manager || !_network.IsListening)) UnregisterNetwork();
        if (_network == null && manager != null && manager.IsListening && manager.CustomMessagingManager != null)
            RegisterNetwork(manager);
        if (_network == null || _network.IsServer || !_network.IsConnectedClient ||
            _receivedRevision != 0 || Time.unscaledTime < _nextRequest) return;
        _nextRequest = Time.unscaledTime + 2;
        using var request = new FastBufferWriter(1, Allocator.Temp);
        _network.CustomMessagingManager.SendNamedMessage(RequestMessage, NetworkManager.ServerClientId, request);
    }

    private void RegisterNetwork(NetworkManager manager)
    {
        _network = manager;
        _revision = 1;
        var messages = manager.CustomMessagingManager;
        messages.RegisterNamedMessageHandler(DataMessage, ReceiveData);
        messages.RegisterNamedMessageHandler(AckMessage, ReceiveAck);
        messages.RegisterNamedMessageHandler(RequestMessage, ReceiveRequest);
        manager.OnClientConnectedCallback += SendToClient;
        manager.OnClientDisconnectCallback += Disconnect;
        if (manager.IsServer) Publish();
    }

    private void UnregisterNetwork()
    {
        if (_network == null) return;
        var messages = _network.CustomMessagingManager;
        messages?.UnregisterNamedMessageHandler(DataMessage);
        messages?.UnregisterNamedMessageHandler(AckMessage);
        messages?.UnregisterNamedMessageHandler(RequestMessage);
        _network.OnClientConnectedCallback -= SendToClient;
        _network.OnClientDisconnectCallback -= Disconnect;
        foreach (var transfer in _clients.Values)
            if (transfer.Job != null) StopCoroutine(transfer.Job);
        _clients.Clear();
        _network = null;
        _incoming = null;
        _receivedRevision = _incomingRevision = _receivedBytes = 0;
        _nextRequest = 0;
        Close();
        Apply(new SceneProps(), new Dictionary<string, Texture2D>());
    }

    private void Publish()
    {
        if (_network == null || !_network.IsServer) return;
        _revision++;
        foreach (ulong client in _network.ConnectedClientsIds) SendToClient(client);
    }

    internal void SendToClient(ulong client)
    {
        if (_network == null || !_network.IsServer || client == NetworkManager.ServerClientId ||
            !_network.ConnectedClients.ContainsKey(client)) return;
        if (!_clients.TryGetValue(client, out var transfer))
            _clients.Add(client, transfer = new ClientTransfer());
        if (transfer.Job == null && transfer.Completed != _revision)
            transfer.Job = StartCoroutine(SendPending(client, transfer));
    }

    private void Disconnect(ulong client)
    {
        if (_clients.Remove(client, out var transfer) && transfer.Job != null) StopCoroutine(transfer.Job);
    }

    private void ReceiveRequest(ulong client, FastBufferReader reader) => SendToClient(client);

    private IEnumerator SendPending(ulong client, ClientTransfer transfer)
    {
        yield return null;
        while (transfer.Completed != _revision && _network != null && _network.IsListening)
        {
            var state = Capture();
            transfer.Revision = _revision;
            transfer.Acknowledged = 0;
            var delta = new SceneProps
            {
                images = state.images.Where(image => !transfer.Images.Any(old =>
                    old.id == image.id && old.name == image.name && old.png == image.png)).ToArray(),
                objects = state.objects
            };
            byte[] data = Encoding.UTF8.GetBytes(JsonUtility.ToJson(delta));
            int offset = 0;
            while (offset < data.Length)
            {
                int count = Math.Min(ChunkSize, data.Length - offset);
                while (!NetworkTransferBudget.TryConsume(client, count + 32)) yield return null;
                using (var packet = new FastBufferWriter(count + 12, Allocator.Temp))
                {
                    packet.WriteValueSafe(transfer.Revision);
                    packet.WriteValueSafe(data.Length);
                    packet.WriteValueSafe(offset);
                    packet.WriteBytesSafe(data, count, offset);
                    _network.CustomMessagingManager.SendNamedMessage(DataMessage, client, packet, Delivery);
                }
                offset += count;
                if (offset % (BatchSize * ChunkSize) != 0 && offset != data.Length) continue;
                float deadline = Time.unscaledTime + 5;
                while (transfer.Acknowledged < offset && Time.unscaledTime < deadline) yield return null;
                if (transfer.Acknowledged < offset) break;
            }
            if (transfer.Acknowledged == data.Length)
            {
                transfer.Completed = transfer.Revision;
                transfer.Images = state.images;
            }
            else
            {
                // Retry a complete state. The peer may have applied the previous revision even if its ACK was lost.
                transfer.Images = Array.Empty<ScenePropImage>();
                yield return null;
            }
        }
        transfer.Job = null;
    }

    private void ReceiveAck(ulong client, FastBufferReader reader)
    {
        if (_network == null || !_network.IsServer || !_clients.TryGetValue(client, out var transfer) ||
            !reader.TryBeginRead(8)) return;
        reader.ReadValueSafe(out int revision);
        reader.ReadValueSafe(out int offset);
        if (transfer.Revision == revision && offset > 0 && offset <= MaxWireBytes)
            transfer.Acknowledged = Math.Max(transfer.Acknowledged, offset);
    }

    private void ReceiveData(ulong sender, FastBufferReader reader)
    {
        if (_network == null || _network.IsServer || sender != NetworkManager.ServerClientId ||
            !reader.TryBeginRead(12)) return;
        reader.ReadValueSafe(out int revision);
        reader.ReadValueSafe(out int length);
        reader.ReadValueSafe(out int offset);
        if (revision < _receivedRevision || length <= 0 || length > MaxWireBytes || offset < 0 || offset >= length) return;
        int count = Math.Min(ChunkSize, length - offset);
        if (!reader.TryBeginRead(count)) return;

        if (revision > _receivedRevision)
        {
            if (offset == 0)
            {
                _incoming = new byte[length];
                _incomingRevision = revision;
                _receivedBytes = 0;
            }
            if (_incoming == null || _incomingRevision != revision || length != _incoming.Length ||
                offset != _receivedBytes) return;
            reader.ReadBytesSafe(ref _incoming, count, offset);
            _receivedBytes += count;
            if (_receivedBytes == length)
            {
                try
                {
                    var state = JsonUtility.FromJson<SceneProps>(Encoding.UTF8.GetString(_incoming));
                    var images = _state.images.ToDictionary(image => image.id);
                    foreach (var image in state.images) images[image.id] = image;
                    state.images = state.objects.Select(prop => prop.imageId).Distinct().Select(id => images[id]).ToArray();
                    state.Validate();
                    Apply(state, PrepareTextures(state, reuse: true));
                    _receivedRevision = revision;
                }
                catch (Exception ex) { Debug.LogWarning("[SceneProps] " + ex.Message); return; }
                finally { _incoming = null; }
            }
        }
        int end = offset + count;
        if (end != length && end % (BatchSize * ChunkSize) != 0) return;
        using var ack = new FastBufferWriter(8, Allocator.Temp);
        ack.WriteValueSafe(revision);
        ack.WriteValueSafe(end);
        _network.CustomMessagingManager.SendNamedMessage(AckMessage, NetworkManager.ServerClientId, ack);
    }
}
