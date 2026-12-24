using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public partial class TokenController
{
    internal static readonly HashSet<TokenController> RemoteRouteTokens = new();
    private readonly Dictionary<ulong, int> _closedRouteGestures = new();
    private readonly HashSet<ulong> _routeObservers = new();
    private readonly Dictionary<ulong, int> _closedRemoteRoutes = new();
    private ulong _routePublisher = ulong.MaxValue, _remotePublisher = ulong.MaxValue;
    private int _publishedGesture, _publishedSequence, _remoteScene, _remoteGesture, _remoteSequence;
    private float _nextRouteRelay, _remoteRouteDeadline;
    internal Vector2Int RemoteRouteStart { get; private set; }
    internal byte[] RemoteRouteSteps { get; private set; }

    private static GridManager _relayGrid;
    private static FogVisibility _relayGeometry;
    private static int _relayFrame = -1;

    internal void PublishBoardRoute(int gesture, int sequence, bool formation, int scene, Vector2Int start, byte[] steps)
    {
        if (IsSpawned && CanSelectForMovement && steps.Length > 0)
            PublishBoardRouteRpc(gesture, sequence, formation, scene, start.x, start.y, steps);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone, Delivery = RpcDelivery.Unreliable)]
    private void PublishBoardRouteRpc(int gesture, int sequence, bool formation, int scene, int x, int y, byte[] steps,
        RpcParams rpc = default)
    {
        ulong sender = rpc.Receive.SenderClientId;
        if (scene != FormationSceneVersion || gesture <= 0 || sequence <= 0 || steps == null ||
            steps.Length == 0 || steps.Length > TokenCellRoute.MaxSteps || !CanClientStartDrag(sender) ||
            (_closedRouteGestures.TryGetValue(sender, out int closed) && gesture <= closed)) return;
        if (formation ? DragLease.IsHeld : !DragLease.CanControl(sender, gesture, Time.unscaledTimeAsDouble)) return;
        if (_routePublisher == sender && (gesture < _publishedGesture ||
            (gesture == _publishedGesture && (sequence <= _publishedSequence || Time.unscaledTime < _nextRouteRelay)))) return;

        if (_relayFrame != Time.frameCount)
        {
            _relayFrame = Time.frameCount;
            _relayGrid = FindAnyObjectByType<GridManager>();
            if (_relayGrid != null)
            {
                _relayGeometry = new FogVisibility(SceneEditor.Instance?.Model.Snapshot() ?? new SceneGeometry());
            }
        }
        var grid = _relayGrid;
        var start = new Vector2Int(x, y);
        if (grid == null || !TokenCellRoute.InBounds(grid, start) || grid.GetGridPosition(CommittedPosition) != start) return;
        if (!NetworkPermissions.IsHostClient(sender) && SceneFileStore.MovementPolicy == PlayerMovementPolicy.Step &&
            (steps.Length != 1 || MovementRisk.SingleStep(start, TokenCellRoute.Next(start, steps[0])) !=
                TokenCellRoute.Next(start, steps[0]))) return;

        // Validate the route without letting any preview update move the token or reveal fog.
        var valid = new List<byte>(steps.Length);
        var cell = start;
        foreach (byte step in steps)
        {
            if (step > 7) break;
            var next = TokenCellRoute.Next(cell, step);
            if (!TokenCellRoute.InBounds(grid, next) ||
                !TokenCellRoute.CanEnter(_relayGeometry, cell, next, null)) break;
            valid.Add(step);
            cell = next;
        }
        if (valid.Count == 0) return;

        if (_routePublisher != sender || _publishedGesture != gesture) CloseRelayedRoute();
        _routePublisher = sender;
        _publishedGesture = gesture;
        _publishedSequence = sequence;
        _nextRouteRelay = Time.unscaledTime + .075f;
        var currentObservers = new HashSet<ulong>();
        var fog = FogManager.Instance;
        foreach (ulong recipient in NetworkManager.ConnectedClientsIds)
        {
            if (recipient == sender || !CanReceiveRoute(recipient, fog)) continue;

            int count = VisibleRouteLength(valid, start, grid, fog, recipient);
            if (count == 0) continue;
            currentObservers.Add(recipient);
            var projection = new byte[count];
            valid.CopyTo(0, projection, 0, count);
            if (IsHost && recipient == NetworkManager.ServerClientId)
                DisplayBoardRoute(sender, gesture, sequence, scene, x, y, projection);
            else DisplayBoardRouteRpc(sender, gesture, sequence, scene, x, y, projection,
                RpcTarget.Single(recipient, RpcTargetUse.Temp));
        }

        foreach (ulong recipient in _routeObservers)
        {
            if (!currentObservers.Contains(recipient) && CanAddressRouteObserver(recipient))
                SendBoardRouteEnd(recipient, sender, gesture, sequence, false);
        }
        _routeObservers.Clear();
        _routeObservers.UnionWith(currentObservers);
    }

    private bool CanAddressRouteObserver(ulong observer) =>
        IsHost && observer == NetworkManager.ServerClientId ||
        NetworkManager.ConnectedClients.ContainsKey(observer) && NetworkObject.IsNetworkVisibleTo(observer);

    private bool CanReceiveRoute(ulong recipient, FogManager fog) =>
        CanAddressRouteObserver(recipient) &&
        (NetworkPermissions.IsHostClient(recipient) ||
            HostSceneCurtain.Instance?.IsClientSynchronizing(recipient) != true &&
            !IsHidden && (fog == null || fog.CanSeeToken(recipient, this)));

    private static int VisibleRouteLength(List<byte> steps, Vector2Int start, GridManager grid, FogManager fog, ulong recipient)
    {
        if (fog == null || !fog.Enabled || NetworkPermissions.IsHostClient(recipient)) return steps.Count;
        var cell = start;
        var world = grid.GetCellCenter(cell.x, cell.y);
        if (!fog.IsVisible(world)) return 0;
        int count = 0;
        foreach (byte step in steps)
        {
            cell = TokenCellRoute.Next(cell, step);
            var next = grid.GetCellCenter(cell.x, cell.y);
            if (!fog.IsVisible(next) || !fog.IsVisible(Vector3.Lerp(world, next, .5f))) break;
            count++;
            world = next;
        }
        return count;
    }

    [Rpc(SendTo.SpecifiedInParams, Delivery = RpcDelivery.Unreliable)]
    private void DisplayBoardRouteRpc(ulong publisher, int gesture, int sequence, int scene, int x, int y, byte[] steps,
        RpcParams rpc = default) => DisplayBoardRoute(publisher, gesture, sequence, scene, x, y, steps);

    private void DisplayBoardRoute(ulong publisher, int gesture, int sequence, int scene, int x, int y, byte[] steps)
    {
        if (scene != FormationSceneVersion || !IsVisibleToLocalPlayer ||
            (_closedRemoteRoutes.TryGetValue(publisher, out int closed) && gesture <= closed) ||
            (_remotePublisher == publisher && (gesture < _remoteGesture ||
                gesture == _remoteGesture && sequence <= _remoteSequence))) return;
        _remotePublisher = publisher;
        _remoteScene = scene;
        _remoteGesture = gesture;
        _remoteSequence = sequence;
        RemoteRouteStart = new Vector2Int(x, y);
        RemoteRouteSteps = steps;
        _remoteRouteDeadline = Time.unscaledTime + .52f;
        RemoteRouteTokens.Add(this);
    }

    internal void EndBoardRoute(int gesture)
    {
        if (IsSpawned && gesture > 0) EndBoardRouteRpc(gesture, FormationSceneVersion);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void EndBoardRouteRpc(int gesture, int scene, RpcParams rpc = default)
    {
        ulong sender = rpc.Receive.SenderClientId;
        if (scene != FormationSceneVersion || gesture <= 0) return;
        if (_routePublisher == sender && _publishedGesture == gesture)
            CloseRelayedRoute();
        else if (CanControlClient(sender) && (!_closedRouteGestures.TryGetValue(sender, out int closed) || gesture > closed))
            _closedRouteGestures[sender] = gesture;
    }

    private void CloseRelayedRoute()
    {
        if (_routePublisher == ulong.MaxValue) return;
        _closedRouteGestures[_routePublisher] = _publishedGesture;
        foreach (ulong recipient in _routeObservers)
            if (CanAddressRouteObserver(recipient))
                SendBoardRouteEnd(recipient, _routePublisher, _publishedGesture, _publishedSequence, true);
        _routeObservers.Clear();
        _routePublisher = ulong.MaxValue;
    }

    private void SendBoardRouteEnd(ulong recipient, ulong publisher, int gesture, int sequence, bool ended)
    {
        if (IsHost && recipient == NetworkManager.ServerClientId) HideBoardRoute(publisher, gesture, sequence, ended);
        else HideBoardRouteRpc(publisher, gesture, sequence, ended, RpcTarget.Single(recipient, RpcTargetUse.Temp));
    }

    [Rpc(SendTo.SpecifiedInParams)]
    private void HideBoardRouteRpc(ulong publisher, int gesture, int sequence, bool ended, RpcParams rpc = default) =>
        HideBoardRoute(publisher, gesture, sequence, ended);

    private void HideBoardRoute(ulong publisher, int gesture, int sequence, bool ended)
    {
        if (ended && (!_closedRemoteRoutes.TryGetValue(publisher, out int closed) || gesture > closed))
            _closedRemoteRoutes[publisher] = gesture;
        if (_remotePublisher == publisher && gesture == _remoteGesture && (ended || sequence >= _remoteSequence))
        {
            _remoteSequence = sequence;
            DropRemoteRoute();
        }
    }

    private void DropRemoteRoute()
    {
        RemoteRouteSteps = null;
        RemoteRouteTokens.Remove(this);
    }

    private void TickBoardRoute()
    {
        if (RemoteRouteSteps != null && (Time.unscaledTime >= _remoteRouteDeadline || _remoteScene != FormationSceneVersion || !IsVisibleToLocalPlayer)) DropRemoteRoute();
        if (IsServer && _routePublisher != ulong.MaxValue &&
            (!CanClientStartDrag(_routePublisher) || Time.unscaledTime > _nextRouteRelay + .48f)) CloseRelayedRoute();
    }

    private void ResetBoardRoute()
    {
        DropRemoteRoute();
        _routeObservers.Clear();
        _closedRouteGestures.Clear();
        _closedRemoteRoutes.Clear();
        _routePublisher = _remotePublisher = ulong.MaxValue;
    }
}
