using System.Numerics;

namespace ULKHelper.Automation;

internal interface INavigationMesh
{
    bool Ready { get; }
    bool SupportsRouteEstimates => false;
    bool Busy { get; }
    IReadOnlyList<Vector3> Route { get; }
    Vector3? Ground(Vector3 position, bool unknownHeight);
    Task<List<Vector3>> FindPath(Vector3 from, Vector3 to, CancellationToken cancellation);
    bool? ClearCliffDrop(CliffDrop drop) => null;
    bool IsCliffGrounded(Vector3 player) => false;
    void Move(List<Vector3> route);
    void Stop();
}

internal sealed class DestinationNavigationHelper(INavigationMesh mesh) : IDisposable
{
    private MapDestination? destination;
    private WorldContext context;
    private DateTimeOffset started, departAt;
    private bool refined, unknownDestinationHeight = true;
    private Vector3 target;
    private float arrivalRadius = 3;
    private float nearbyGroundRadius;
    private Vector3 requestedGround;
    private Func<Vector3, bool>? groundFilter;
    private readonly NavigationEndpoint endpoint = new(mesh);
    private bool relaxedArrival;
    private float? verifiedEndpointTolerance;
    private bool expandGroundSearch;
    private bool randomGroundSearch;
    private Vector3 progressPosition;
    private DateTimeOffset progressAt;
    private List<Vector3> issued = [];
    private CancellationTokenSource? cancellation;
    private Task<List<Vector3>>? path;
    private MapDestination? arrival;
    public bool Active { get; private set; }
    public bool MovementStalled { get; private set; }
    public bool EndpointUnreachable { get; private set; }
    public string Status { get; private set; } = "尚未开始导航。";
    public Vector3? Target => Active ? target : null;
    public bool OwnsMovement => Active && !mesh.Busy && NavigationRules.OwnsRoute(mesh.Route, issued);

    public MapDestination? TakeArrival() { var value = arrival; arrival = null; return value; }

    public void Start(MapDestination goal, WorldContext world, Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now, bool waitWithoutFate = true, float arrivalRadius = 3, bool unknownHeight = true, bool relaxedArrival = false, float nearbyGroundRadius = 25, Func<Vector3, bool>? groundFilter = null, float? verifiedEndpointTolerance = null, float? groundSearchRadius = null, bool expandGroundSearch = false, bool randomGroundSearch = false)
    {
        if (Active) { Status = "请先停止当前导航。"; return; }
        if (goal.Territory != world.Territory || goal.Map != world.Map) { Status = "目的地不在当前地图。"; return; }
        if (!NavigationRules.Finite(goal.Position) || !NavigationRules.Finite(player)) { Status = "坐标无效。"; return; }
        try
        {
            if (!mesh.Ready) { Status = "vnavmesh 未加载或当前地图网格未就绪。"; return; }
            if (mesh.Busy || mesh.Route.Count > 0) { Status = "vnavmesh 正被其他任务使用。"; return; }
            destination = goal; unknownDestinationHeight = unknownHeight;
            this.groundFilter = groundFilter;
            this.expandGroundSearch = expandGroundSearch;
            this.randomGroundSearch = randomGroundSearch;
            this.relaxedArrival = relaxedArrival;
            this.verifiedEndpointTolerance = verifiedEndpointTolerance;
            this.nearbyGroundRadius = groundSearchRadius is { } radius
                ? Math.Clamp(radius, 0, NavigationGround.SearchRadius)
                : Math.Max(nearbyGroundRadius, NavigationGround.SearchRadius);
            this.arrivalRadius = relaxedArrival ? 5 : Math.Clamp(arrivalRadius, .5f, 3);
            context = world;
            started = now;
            MovementStalled = EndpointUnreachable = false;
            refined = false;
            issued = [];
            Active = true;
            var fate = NavigationRules.FindFate(goal.Position, fates);
            var distance = ArrivalRules.WaitDistance(25, fate?.Level, fate?.PlayerLevel);
            target = fate == null ? goal.Position : ArrivalRules.Position(player, fate.Position, distance);
            arrival = null;
            departAt = fate == null && waitWithoutFate ? now.AddSeconds(2) : now;
            Status = fate != null ? $"目标：{fate.Name} 中心前方 {distance:0} 米。"
                : waitWithoutFate ? "附近无 FATE，等待 2 秒后出发。" : "准备直接寻路。";
            if (fate != null) RequestPath(player, false);
        }
        catch (Exception ex) { Stop("无法开始导航：" + ex.Message); }
    }

    public void Tick(WorldContext world, Vector3 player, bool canMove, IReadOnlyList<FateEntry> fates, DateTimeOffset now, bool monitorTreasureMovement = false)
    {
        if (!Active) return;
        try
        {
            if (world != context || !canMove) { Stop("角色状态或地图变化，导航已停止。"); return; }
            if (now - started >= TimeSpan.FromMinutes(5)) { Stop("导航超过 5 分钟，已停止。"); return; }
            if (!mesh.Ready) { Stop("导航网格失效，已停止。"); return; }
            var route = mesh.Route;
            if (issued.Count > 0 && route.Count > 0 && !NavigationRules.OwnsRoute(route, issued))
            { Stop("检测到其他导航路线，已释放控制。"); return; }
            if (issued.Count > 0 && mesh.Busy)
            { Stop("检测到其他寻路请求，已停止本次导航。"); return; }
            if (path != null)
            {
                if (!path.IsCompleted) return;
                endpoint.TakeDestination(out var result, verifiedEndpointTolerance ?? (randomGroundSearch ? .5f : 3));
                path = null;
                cancellation?.Dispose(); cancellation = null;
                if (mesh.Busy || mesh.Route.Count > 0) { Stop("寻路期间出现其他导航任务，已停止。"); return; }
                if (result.Count == 0 || groundFilter?.Invoke(result[^1]) == false)
                {
                    if ((randomGroundSearch || nearbyGroundRadius > 0) && TryNearbyGround(player)) return;
                    EndpointUnreachable = true;
                    Stop(randomGroundSearch ? $"线索目标及周围 {NavigationGround.RandomSearchLimit} 米内未找到完整可达路径。"
                        : nearbyGroundRadius > 0 ? "目标附近未找到完整可达路径。" : "未找到到达终点的完整路径。");
                    return;
                }
                issued = result.ToList();
                mesh.Move(result.ToList());
                progressPosition = player;
                progressAt = now;
                Status = nearbyGroundRadius > 0 && NavigationRules.Distance(requestedGround, target) > 0.5f
                    ? "正在前往目标附近的可达点。" : "正在前往目的地。";
                route = mesh.Route;
            }
            if (now < departAt) return;
            if (!refined && NavigationRules.Distance(player, target) <= 50)
            {
                refined = true;
                var fate = NavigationRules.FindFate(destination!.Position, fates);
                if (fate != null)
                {
                    StopOwnRoute();
                    var distance = ArrivalRules.WaitDistance(30, fate.Level, fate.PlayerLevel);
                    if (NavigationRules.Distance(player, fate.Position) <= distance)
                    { Finish($"已在 FATE 中心 {distance:0} 米内。"); return; }
                    target = ArrivalRules.Position(player, fate.Position, distance);
                    Status = $"接近目的地，改为 {fate.Name} 中心前方 {distance:0} 米。";
                    RequestPath(player, false);
                    return;
                }
            }
            if (NavigationRules.Distance(player, target) <= arrivalRadius && (relaxedArrival || Math.Abs(player.Y - target.Y) <= 5)
                && groundFilter?.Invoke(player) != false)
            { Finish("已到达目的地。"); return; }
            if (issued.Count > 0 && route.Count == 0)
            {
                if (relaxedArrival) Finish("移动已结束，继续触发。");
                else { EndpointUnreachable = true; Stop("移动已结束，尚未到达目的地。"); }
                return;
            }
            if (monitorTreasureMovement && issued.Count > 0 && now - progressAt >= TimeSpan.FromSeconds(3))
            {
                if (Vector3.DistanceSquared(player, progressPosition) < .2f * .2f)
                {
                    MovementStalled = true;
                    Stop("寻宝移动连续 3 秒位移不足 0.2 米。");
                    return;
                }
                progressPosition = player;
                progressAt = now;
            }
            else if (!monitorTreasureMovement && verifiedEndpointTolerance != null && issued.Count > 0)
            {
                if (Vector3.DistanceSquared(player, progressPosition) >= .5f * .5f)
                {
                    progressPosition = player;
                    progressAt = now;
                }
                else if (now - progressAt >= TimeSpan.FromSeconds(3))
                {
                    MovementStalled = true;
                    Stop("路线连续 3 秒未取得移动进展。");
                    return;
                }
            }
            if (issued.Count == 0 && path == null) RequestPath(player, unknownDestinationHeight && destination!.Position == target);
        }
        catch (Exception ex) { Stop("导航失败：" + ex.Message); }
    }

    private void RequestPath(Vector3 player, bool unknownHeight)
    {
        if (mesh.Busy || mesh.Route.Count > 0) { Stop("vnavmesh 正被其他任务使用。"); return; }
        requestedGround = target;
        endpoint.Start(target, unknownHeight, nearbyGroundRadius, groundFilter, expandGroundSearch, randomGroundSearch,
            preferCurrentFloor: context.Territory == PagosCliffRoutes.Territory);
        if (!TryNearbyGround(player))
        {
            EndpointUnreachable = true;
            Stop($"目标及周围 {(randomGroundSearch ? NavigationGround.RandomSearchLimit : nearbyGroundRadius):0.#} 米内未找到可行走地面。");
        }
    }

    private bool TryNearbyGround(Vector3 player)
    {
        cancellation?.Dispose(); cancellation = new();
        path = endpoint.Next(player, cancellation.Token);
        if (path == null) return false;
        target = endpoint.Point;
        Status = "正在检查终点的完整可达路径。";
        return true;
    }

    private void StopOwnRoute()
    {
        var route = mesh.Route;
        if (NavigationRules.OwnsRoute(route, issued)) mesh.Stop();
        issued = [];
    }

    public void Stop(string reason = "已手动停止导航。")
    {
        arrival = null;
        endpoint.Reset();
        Active = false;
        cancellation?.Cancel(); cancellation?.Dispose(); cancellation = null;
        if (path != null)
            _ = path.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        path = null;
        try { StopOwnRoute(); }
        catch { issued = []; } // The optional IPC provider can disappear during unload.
        Status = reason;
    }

    private void Finish(string reason)
    {
        var goal = destination;
        Stop(reason);
        arrival = goal;
    }

    public void Dispose() => Stop("导航模块已卸载。");
}

internal static class NavigationGround
{
    public const float SearchRadius = 25;
    public const int RandomSearchLimit = 50;

    public static IEnumerable<Vector3> RandomCandidates(INavigationMesh mesh, Vector3 target, bool unknownHeight, bool preferCurrentFloor = false)
    {
        const int radiusStep = 5;
        const int samplesPerRadius = 12;
        var seen = new HashSet<Vector3>();
        // A bunny bearing supplies X/Z only. Try a reachable floor near the probe elevation first.
        if (preferCurrentFloor && unknownHeight && mesh.Ground(target, false) is { } localFloor && Valid(localFloor, .5f)
            && Math.Abs(localFloor.Y - target.Y) <= 8 && seen.Add(localFloor))
            yield return localFloor;
        if (mesh.Ground(target, unknownHeight) is { } exact && Valid(exact, .1f) && seen.Add(exact))
        {
            yield return exact;
        }
        for (var radius = radiusStep; radius <= RandomSearchLimit; radius += radiusStep)
        {
            for (var i = 0; i < samplesPerRadius; i++)
            {
                var angle = Random.Shared.NextSingle() * MathF.Tau;
                var distance = radius * MathF.Sqrt(Random.Shared.NextSingle());
                var sample = target + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * distance;
                if (mesh.Ground(sample, unknownHeight) is { } point && Valid(point, radius) && seen.Add(point))
                    yield return point;
            }
        }

        bool Valid(Vector3 point, float radius) => NavigationRules.Finite(point)
            && NavigationRules.Distance(point, target) <= radius
            && (unknownHeight || MathF.Abs(point.Y - target.Y) <= 8);
    }
    public static IEnumerable<Vector3> Candidates(INavigationMesh mesh, Vector3 target, bool unknownHeight, float radius = SearchRadius, bool expandOnce = false)
    {
        var seen = new HashSet<Vector3>();
        foreach (var point in CandidatesWithin(mesh, target, unknownHeight, radius))
            if (seen.Add(point)) yield return point;
        if (expandOnce && radius > 0)
            foreach (var point in CandidatesWithin(mesh, target, unknownHeight, radius * 1.5f))
                if (seen.Add(point)) yield return point;
    }
    private static IEnumerable<Vector3> CandidatesWithin(INavigationMesh mesh, Vector3 target, bool unknownHeight, float radius)
    {
        var centre = mesh.Ground(target, unknownHeight);
        if (centre is { } exact && Valid(exact) && NavigationRules.Distance(exact, target) < .1f)
        {
            yield return exact;
        }

        var candidates = new List<Vector3>();
        var yieldedCentre = centre is { } first && Valid(first) && NavigationRules.Distance(first, target) < .1f;
        if (centre is { } initial && Valid(initial) && !yieldedCentre) candidates.Add(initial);
        foreach (var sample in NavigationRules.NearbyGroundSamples(target, radius).Skip(1))
            if (mesh.Ground(sample, unknownHeight) is { } point && Valid(point)
                && (!yieldedCentre || Vector3.DistanceSquared(point, centre!.Value) >= .25f)
                && !candidates.Any(p => Vector3.DistanceSquared(p, point) < .25f)) candidates.Add(point);
        foreach (var point in candidates.OrderBy(p => NavigationRules.Distance(p, target))
            .ThenBy(p => Math.Abs(p.Y - target.Y))) yield return point;

        bool Valid(Vector3 point) => NavigationRules.Finite(point)
            && NavigationRules.Distance(point, target) <= radius + .001f
            && (unknownHeight || Math.Abs(point.Y - target.Y) <= 8);
    }
}

// Poll the returned task on the framework thread. This helper never starts movement.
// TakeDestination returns a coordinate only after a complete path has been confirmed.
internal sealed class NavigationEndpoint(INavigationMesh mesh)
{
    private IEnumerator<Vector3>? candidates;
    private Task<List<Vector3>>? pending;
    public Vector3 Point { get; private set; }
    public void Start(Vector3 destination, bool unknownHeight, float radius = NavigationGround.SearchRadius,
        Func<Vector3, bool>? filter = null, bool expandOnce = false, bool randomSearch = false, bool preferCurrentFloor = false)
    {
        Reset();
        var points = randomSearch ? NavigationGround.RandomCandidates(mesh, destination, unknownHeight, preferCurrentFloor)
            : NavigationGround.Candidates(mesh, destination, unknownHeight, Math.Max(0, radius), expandOnce);
        candidates = points.Where(p => filter?.Invoke(p) != false).GetEnumerator();
    }
    public Task<List<Vector3>>? Next(Vector3 origin, CancellationToken token)
    {
        if (candidates?.MoveNext() != true) return null;
        Point = candidates.Current;
        return pending = mesh.FindPath(origin, Point, token);
    }
    public Vector3? TakeDestination(out List<Vector3> route, float tolerance = 3)
    {
        var result = pending!.GetAwaiter().GetResult();
        pending = null;
        var valid = result.Count > 0 && result.All(NavigationRules.Finite) && Vector3.Distance(result[^1], Point) <= tolerance;
        route = valid ? result : [];
        return valid ? Point : null;
    }
    public void Reset() { candidates?.Dispose(); candidates = null; pending = null; }
}
