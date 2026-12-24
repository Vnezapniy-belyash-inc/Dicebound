using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

public partial class TokenController
{
    internal const int MaxFormationSize = 64;
    internal const int MaxRouteWaypoints = 12;
    internal static int FormationSceneVersion => MapSync.Instance != null ? MapSync.Instance.LocalSceneVersion : -1;
    internal bool CanSelectForMovement => IsSpawned && CanStartLocalDrag;
    internal bool UsesSingleStep => !IsHost && _netMovementPolicy.Value == (int)PlayerMovementPolicy.Step;
    internal bool CanGroupPreview => CanSelectForMovement && !IsLocalDragActiveAny();

    private sealed class FormationMove
    {
        public int Scene, GeometryRevision;
        public ulong Client;
        public TokenController[] Tokens;
        public Vector3[] Starts, Targets, Waypoints;
        public PlayerMovementPolicy Policy;
    }

    private FormationMove _formationRequest;

    internal void RequestFormationMove(ulong[] members, Vector3[] starts, Vector3 target, Vector3[] waypoints, int scene)
    {
        if (CanSelectForMovement)
            RequestFormationMoveRpc(members, starts, target, waypoints, scene);
    }

    [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
    private void RequestFormationMoveRpc(ulong[] members, Vector3[] starts, Vector3 target, Vector3[] waypoints,
        int scene, RpcParams rpc = default)
    {
        ulong client = rpc.Receive.SenderClientId;
        if (scene != FormationSceneVersion || members == null || starts == null || waypoints == null ||
            members.Length == 0 || members.Length > MaxFormationSize || starts.Length != members.Length ||
            members[0] != NetworkObjectId || waypoints.Length > MaxRouteWaypoints || !ValidDragVector(target) ||
            !ValidDragVector(starts[0]))
        {
            ReportFormation(client, "Перемещение недоступно. Повторите попытку.");
            return;
        }

        var grid = FindAnyObjectByType<GridManager>();
        if (grid == null) return;
        var move = new FormationMove
        {
            Scene = scene,
            GeometryRevision = SceneEditor.Instance?.GeometryRevision ?? 0,
            Client = client,
            Tokens = new TokenController[members.Length],
            Starts = starts,
            Targets = new Vector3[members.Length],
            Waypoints = waypoints,
            Policy = SceneFileStore.MovementPolicy
        };
        bool master = NetworkPermissions.IsHostClient(client);
        var origin = grid.GetGridPosition(starts[0]);
        var destination = grid.GetGridPosition(target);
        if (origin.x < 0 || destination.x < 0)
        {
            ReportFormation(client, "Цель вне карты.");
            return;
        }

        if (!master && move.Policy == PlayerMovementPolicy.Step)
        {
            destination = MovementRisk.SingleStep(origin, destination);
            move.Waypoints = Array.Empty<Vector3>();
        }

        Vector3 delta = grid.GetCellCenter(destination.x, destination.y) - grid.GetCellCenter(origin.x, origin.y);
        delta.y = 0;
        if (delta.sqrMagnitude < .000001f) return;
        for (int i = 0; i < members.Length; i++)
        {
            if (!ValidDragVector(starts[i]) || !NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(members[i], out var obj) ||
                !obj.TryGetComponent(out TokenController member))
            {
                ReportFormation(client, "Перемещение недоступно. Проверьте выбранные фигуры.");
                return;
            }
            move.Tokens[i] = member;
            move.Targets[i] = starts[i] + delta;
        }

        if (!ValidateFormation(move, grid, false, out bool review))
        {
            ReportFormation(client, "Перемещение недоступно. Выберите другую цель или повторите попытку.");
            return;
        }
        if (!review)
        {
            CommitFormation(move, grid);
            return;
        }

        _formationRequest = move;
        _movementFrom = starts[0];
        _movementTo = move.Targets[0];
        _movementClient = client;
        _movementPolicy = move.Policy;
        _movementDeadline = Time.unscaledTimeAsDouble + 30;
        _movementRequestId++;
        _movementPending = true;
        MovementPromptRpc(_movementRequestId, move.Policy == PlayerMovementPolicy.Approval, move.Tokens.Length,
            RpcTarget.Single(client, RpcTargetUse.Temp));
    }

    private void ReportFormation(ulong client, string text)
    {
        if (NetworkManager.ConnectedClients.ContainsKey(client))
            MovementNoticeRpc(text, RpcTarget.Single(client, RpcTargetUse.Temp));
    }

    private bool ValidateFormation(FormationMove move, GridManager grid, bool answering, out bool review, bool checkRoute = true)
    {
        review = false;
        if (grid == null || move.Scene != FormationSceneVersion ||
            !NetworkManager.ConnectedClients.ContainsKey(move.Client)) return false;
        bool master = NetworkPermissions.IsHostClient(move.Client);
        if (!master && (move.Policy != SceneFileStore.MovementPolicy || answering &&
            move.GeometryRevision != (SceneEditor.Instance?.GeometryRevision ?? 0))) return false;

        var members = new HashSet<TokenController>();
        var reservations = new Dictionary<Vector2Int, int>();
        var targets = new HashSet<Vector2Int>();
        for (int i = 0; i < move.Tokens.Length; i++)
        {
            var token = move.Tokens[i];
            if (token == null || !token.IsSpawned || !members.Add(token) || !token.CanClientStartDrag(move.Client) ||
                token.IsLocalDragActiveAny() || (token._movementPending && !(answering && token == this)) ||
                (token.CommittedPosition - move.Starts[i]).sqrMagnitude > .0001f) return false;
            if (token._currentCell.x >= 0)
                reservations[token._currentCell] = reservations.TryGetValue(token._currentCell, out int n) ? n + 1 : 1;
        }
        var geometry = checkRoute && !master && move.Policy == PlayerMovementPolicy.Step
            ? new FogVisibility(SceneEditor.Instance?.Model.Snapshot() ?? new SceneGeometry()) : null;
        for (int i = 0; i < move.Tokens.Length; i++)
        {
            var cell = grid.GetGridPosition(move.Targets[i]);
            reservations.TryGetValue(cell, out int released);
            if (cell.x < 0 || !targets.Add(cell) || grid.TokenReservations(cell) > released) return false;
            if (!checkRoute) continue;
            Vector3 offset = move.Starts[i] - move.Starts[0];
            Vector3 from = move.Starts[i];
            for (int j = 0; j <= move.Waypoints.Length; j++)
            {
                Vector3 to = j == move.Waypoints.Length ? move.Targets[i] : move.Waypoints[j] + offset;
                to.y = from.y;
                if (!ValidDragVector(to) || grid.GetGridPosition(to).x < 0) return false;
                if (master || move.Policy == PlayerMovementPolicy.Free) { from = to; continue; }
                if (move.Policy == PlayerMovementPolicy.Step)
                {
                    Vector3 a = grid.WorldToGridCoordinates(from);
                    Vector3 b = grid.WorldToGridCoordinates(to);
                    if (!geometry.HasLineOfSight(new Vector2(a.x, a.z), new Vector2(b.x, b.z))) return false;
                }
                else
                    review |= MovementNeedsReview(grid, from, to);
                from = to;
            }
        }
        return true;
    }

    private void CommitFormation(FormationMove move, GridManager grid)
    {
        var memory = FogManager.Instance?.Capture(true);
        ApplyFormation(grid, move.Tokens, move.Targets);
        GameMasterUndo.Record("перемещение группы", () =>
        {
            if (this == null || !IsSpawned) throw new InvalidOperationException("Состав группы изменился.");
            var undo = new FormationMove
            {
                Scene = move.Scene,
                Client = NetworkManager.ServerClientId,
                Tokens = move.Tokens,
                Starts = move.Targets,
                Targets = move.Starts,
                Waypoints = Array.Empty<Vector3>()
            };
            var currentGrid = FindAnyObjectByType<GridManager>();
            if (!ValidateFormation(undo, currentGrid, false, out _))
                throw new InvalidOperationException("Исходные клетки недоступны или состав группы изменился.");
            ApplyFormation(currentGrid, undo.Tokens, undo.Targets);
            if (memory != null) FogManager.Instance?.Restore(memory, false);
        });
    }

    private static void ApplyFormation(GridManager grid, TokenController[] tokens, Vector3[] targets)
    {
        foreach (var token in tokens)
        {
            grid.ReleaseCell(token._currentCell);
            token._currentCell = new Vector2Int(-1, -1);
        }
        for (int i = 0; i < tokens.Length; i++) tokens[i].RestorePosition(targets[i]);
    }

    internal string DescribeMovementRequest(GridManager grid)
    {
        if (_formationRequest == null) return MovementCoordinates(grid, TokenName, _movementFrom, _movementTo);
        var move = _formationRequest;
        var descriptions = new string[move.Tokens.Length];
        for (int i = 0; i < descriptions.Length; i++)
            descriptions[i] = MovementCoordinates(grid, move.Tokens[i]?.TokenName ?? "Токен", move.Starts[i], move.Targets[i]);
        return string.Join("\n", descriptions);
    }

    private static string MovementCoordinates(GridManager grid, string name, Vector3 start, Vector3 target)
    {
        if (grid == null) return name;
        var a = grid.GetGridPosition(start);
        var b = grid.GetGridPosition(target);
        return $"{name} · ({a.x + 1}, {a.y + 1}) → ({b.x + 1}, {b.y + 1})";
    }

    private void AnswerFormationMove(bool accepted)
    {
        var move = _formationRequest;
        var grid = FindAnyObjectByType<GridManager>();
        bool valid = accepted && Time.unscaledTimeAsDouble < _movementDeadline && ValidateFormation(move, grid, true, out _);
        ClearMovementRequest(valid ? "Группа перемещена." : "Перемещение группы отменено. Фигуры остались на месте.");
        if (valid) CommitFormation(move, grid);
    }
}
