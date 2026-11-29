using System.Numerics;

namespace ULKHelper.Automation;

internal sealed class CliffEscapeHelper(INavigationMesh mesh, IArrivalActions mount, ICrystalCombat? combat,
    IReadOnlyList<CliffRegion>? regions = null, PagosWalkMode? walkMode = null) : IDisposable
{
    private const float DirectedDropDepth = 2.5f;
    private enum Phase { CheckExit, ApproachPath, LandingPath, Mount, Approach, Edge, Drop, Falling, Landed }
    private Phase phase;
    private CliffDrop[] candidates = [];
    private CliffDrop drop = null!;
    private Vector3 exit;
    private int index, dismounts;
    private DateTimeOffset started, phaseAt, nextDismount;
    private DateTimeOffset? calmAt, landedAt, fightAt;
    private Task<List<Vector3>>? path;
    private CancellationTokenSource? cancel;
    private List<Vector3> approachPath = [], issued = [];
    private readonly TravelMountHelper mounting = new(mount);
    private bool fighting, requireMount, entry;
    private CliffStep? step;
    private Vector3 stablePosition, edgeHold, stepOrigin;
    private DateTimeOffset stepAt, nextGroundCheck;
    private bool directed => step != null;
    private Vector3 Approach => step?.Approach ?? drop.Approach;
    public bool Active { get; private set; }
    public bool Succeeded { get; private set; }
    public bool HandlingCombat => Active;
    public string Status { get; private set; } = "";

    public bool Start(uint territory, Vector3 player, Vector3 escapeTarget, bool summonMount, DateTimeOffset now)
    {
        Stop();
        if (!mesh.SupportsRouteEstimates || !mesh.Ready || mesh.Busy || mesh.Route.Count > 0) return false;
        candidates = (regions ?? IslandCliffRoutes.All).Where(r => r.Territory == territory && IslandCliffRoutes.Contains(r, player))
            .SelectMany(r => r.Drops).Where(IslandCliffRoutes.Valid).OrderBy(d => Vector3.DistanceSquared(player, d.Approach))
            .Take(24).ToArray();
        if (candidates.Length == 0) return false;
        exit = escapeTarget; requireMount = summonMount; started = phaseAt = now;
        Active = true; Succeeded = false; index = 0; mounting.Reset();
        phase = Phase.CheckExit;
        Status = "检查平台出口与下层水晶路线。";
        try { Request(player, exit); }
        catch (Exception ex) { Stop("平台出口查询失败：" + ex.GetBaseException().Message); }
        return true;
    }
    public bool StartDirected(CliffStep configured, Vector3 player, bool enterPlatform, bool summonMount, DateTimeOffset now)
    {
        Stop();
        if (!NavigationRules.Finite(configured.Approach) || !NavigationRules.Finite(configured.Direction)
            || Math.Abs(configured.Direction.LengthSquared() - 1) > .001f || !mesh.SupportsRouteEstimates || !mesh.Ready || mesh.Busy || mesh.Route.Count > 0
            || enterPlatform && walkMode == null)
        { Status = "无可用的已配置崖边路线，未开始移动。"; return false; }
        step = configured; entry = enterPlatform; edgeHold = configured.Approach;
        requireMount = summonMount && enterPlatform; started = phaseAt = now;
        Active = true; mounting.Reset();
        phase = Phase.ApproachPath;
        Status = "核对前往崖边的完整步行路线。";
        try { Request(player, configured.Approach); }
        catch (Exception ex) { Stop("平台入口查询失败：" + ex.GetBaseException().Message); }
        return Active;
    }
    private void Request(Vector3 from, Vector3 to)
    {
        cancel?.Dispose(); cancel = new();
        path = directed && Vector3.DistanceSquared(from, to) <= .0625f
            ? Task.FromResult(new List<Vector3> { to }) : mesh.FindPath(from, to, cancel.Token);
    }
    private List<Vector3>? TakePath(Vector3 target)
    {
        if (path == null || !path.IsCompleted || mesh.Busy) return null;
        List<Vector3> result;
        try { result = path.GetAwaiter().GetResult(); } catch { result = []; }
        path = null; cancel?.Dispose(); cancel = null;
        return result.Count > 0 && result.All(NavigationRules.Finite) && Vector3.Distance(result[^1], target) <= .5f ? result : [];
    }
    private void Next(Vector3 player, DateTimeOffset now)
    {
        StopOwnMovement(); calmAt = null;
        if (index >= candidates.Length) { Stop("平台出口未通过完整路线或现场碰撞检查，已停止，未跳崖。"); return; }
        drop = candidates[index++]; phase = Phase.ApproachPath; phaseAt = now;
        Request(player, drop.Approach);
    }
    public void Tick(Vector3 player, bool mounted, bool casting, bool inCombat, DateTimeOffset now)
    {
        if (!Active) return;
        try
        {
            if (!mesh.Ready || now - started >= TimeSpan.FromMinutes(5)) { Stop("落崖行程超时或网格失效。"); return; }
            if (mesh.Route.Count > 0 && !NavigationRules.OwnsRoute(mesh.Route, issued)) { Stop("其他导航接管，已停止落崖。"); return; }
            if (issued.Count > 0 && mesh.Busy) { Stop("其他寻路接管，已停止落崖。"); return; }
            if (path != null && now - phaseAt > TimeSpan.FromSeconds(15)) { Stop("平台出口寻路超时。"); return; }
            if (phase == Phase.CheckExit)
            {
                if (TakePath(exit) is not { } result) return;
                if (result.Count > 0) { Finish("已有正常步行出口，继续原行程。"); return; }
                Next(player, now); return;
            }
            if (phase == Phase.ApproachPath)
            {
                if (TakePath(Approach) is not { } result) return;
                if (result.Count == 0)
                {
                    if (directed) Stop("前往已登记崖边的路径不完整，未跳崖。");
                    else Next(player, now);
                    return;
                }
                approachPath = result;
                if (directed)
                {
                    phase = Phase.Mount; phaseAt = now; mounting.Reset();
                }
                else
                {
                    phase = Phase.LandingPath; phaseAt = now;
                    Request(drop.Landing, exit); return;
                }
            }
            if (phase == Phase.LandingPath)
            {
                if (TakePath(exit) is not { } result) return;
                if (result.Count == 0) { Next(player, now); return; }
                phase = Phase.Mount; phaseAt = now; mounting.Reset();
            }
            if (phase == Phase.Mount)
            {
                if (mesh.Busy) { Stop("其他寻路接管，未开始平台移动。"); return; }
                if (requireMount && !inCombat && (!directed || Vector3.Distance(player, Approach) > 2))
                {
                    var result = mounting.Tick(mounted, casting, inCombat, now);
                    if (result == TravelMountResult.Failed) { Stop("平台行程无法上坐骑。"); return; }
                    if (result != TravelMountResult.Mounted) return;
                }
                if (casting) return;
                issued = approachPath.ToList(); mesh.Move(issued.ToList());
                phase = Phase.Approach; phaseAt = now; Status = "前往崖边安全检查点。"; return;
            }
            if (phase == Phase.Approach)
            {
                if (Vector3.Distance(player, Approach) > (directed ? .5f : .75f))
                {
                    if (now - phaseAt > TimeSpan.FromSeconds(60) || mesh.Route.Count == 0) Stop("未能到达崖边检查点，未跳崖。");
                    return;
                }
                StopOwnMovement(); phase = Phase.Edge; phaseAt = now; calmAt = null;
                Status = directed ? "已到崖边，确认脱战后沿登记朝向前进。" : "已到崖边，检查战斗和前进空间。";
            }
            if (phase is Phase.Edge or Phase.Landed)
            {
                if (inCombat)
                {
                    calmAt = null; fightAt ??= now;
                    if (now - fightAt >= TimeSpan.FromMinutes(3)) { Stop("崖边清理战斗超过3分钟，已停止。"); return; }
                    if (mounted)
                    {
                        if (directed && !entry)
                        { Status = "骑乘中交战，留在崖上等待脱战。"; return; }
                        if (now < nextDismount || casting) return;
                        if (dismounts++ >= 3) { Stop("无法下坐骑清理战斗，未继续落崖。"); return; }
                        nextDismount = now.AddSeconds(3); mount.Dismount(); return;
                    }
                    if (!fighting)
                    {
                        if (combat == null) { Stop("需要RSR清理崖边战斗，未继续落崖。"); return; }
                        fighting = true;
                        if (combat.BeginCliffCombat(this) is { } error) { Stop(error); return; }
                    }
                    if (!combat!.CliffCombatHealthy(this)) { Stop("崖边自动循环被更改，已停止。"); return; }
                    Status = "原地使用RSR清理战斗，不启用BM/BMR，脱战后继续。"; return;
                }
                if (fighting)
                {
                    if (!combat!.EndCrystalCombat(this)) { Stop("崖边战斗控制未能恢复，已停止。"); return; }
                    fighting = false;
                }
                fightAt = null;
                if (directed && entry && phase == Phase.Edge && mounted)
                {
                    calmAt = null;
                    if (now < nextDismount || casting) return;
                    if (dismounts++ >= 3) { Stop("入台前下坐骑失败，未跳崖。"); return; }
                    nextDismount = now.AddSeconds(3); mount.Dismount(); return;
                }
                calmAt ??= now;
                if (casting || now - calmAt < TimeSpan.FromMilliseconds(500)) return;
                if (phase == Phase.Landed) { Finish("已落地，重新规划水晶或营地路线。"); return; }
                if (Vector3.Distance(player, directed ? edgeHold : Approach) > (directed ? .5f : 1.25f)) { Stop("角色已离开崖边检查点，未跳崖。"); return; }
                if (mesh.Busy) { Stop("其他寻路接管，未跳崖。"); return; }
                if (step is { } configured)
                {
                    if (entry && walkMode?.Set(this, true) != true)
                    { Stop("未能确认走路模式，未跳崖。"); return; }
                    IssueStep(configured, player, now);
                }
                else
                {
                    if (mesh.ClearCliffDrop(drop) != true) { Next(player, now); return; }
                    issued = [drop.Landing]; mesh.Move(issued.ToList());
                }
                phase = Phase.Drop; phaseAt = now; landedAt = null;
                Status = directed ? "已确认脱战，沿登记朝向前进一米。" : "脱战与现场碰撞检查通过，执行下跳。"; return;
            }
            if (phase is Phase.Drop or Phase.Falling)
            {
                var depth = Approach.Y - player.Y;
                var dropDepth = directed ? DirectedDropDepth : 1f;
                // Combat before leaving the ledge must never carry the player into the drop.
                if (phase == Phase.Drop && inCombat && depth <= dropDepth)
                { StopOwnMovement(); edgeHold = player; phase = Phase.Edge; calmAt = null; return; }
                if (now - phaseAt > TimeSpan.FromSeconds(30)) { Stop("未能确认下层落地，已停止。"); return; }
                if (step is { } configured)
                {
                    if (entry && walkMode?.Set(this, true) != true)
                    { Stop("入台走路状态不可用，已停止。"); return; }

                    if (phase == Phase.Drop)
                    {
                        if (depth <= DirectedDropDepth)
                        {
                            var progress = Vector3.Dot(player - stepOrigin, configured.Direction);
                            if (now - stepAt > TimeSpan.FromSeconds(3) && progress < .5f)
                            { Stop("沿指定朝向前进受阻，已停止。"); return; }
                            if (!casting && !inCombat && !mesh.Busy && mesh.Route.Count == 0
                                && progress >= .5f && now - stepAt >= TimeSpan.FromMilliseconds(250))
                                IssueStep(configured, player, now);
                            return;
                        }
                        StopOwnMovement();
                        landedAt = null;
                        nextGroundCheck = default;
                        phase = Phase.Falling;
                        Status = "已离开崖沿，等待在下层落稳。";
                    }

                    if (depth > DirectedDropDepth && PositionStable(player, now, 700) && now >= nextGroundCheck)
                    {
                        nextGroundCheck = now.AddMilliseconds(250);
                        if (mesh.IsCliffGrounded(player) || mesh.Ground(player, unknownHeight: false) is { } point
                            && NavigationRules.Finite(point) && Math.Abs(point.Y - player.Y) <= .75f
                            && NavigationRules.Distance(point, player) <= .75f)
                        {
                            phase = Phase.Landed;
                            calmAt = null;
                            Status = "已在下层落稳，准备接回导航。";
                        }
                    }
                    return;
                }

                if (Vector3.Distance(player, drop.Landing) <= 2 && Math.Abs(player.Y - drop.Landing.Y) <= 1)
                {
                    landedAt ??= now;
                    if (now - landedAt >= TimeSpan.FromMilliseconds(700))
                    { StopOwnMovement(); phase = Phase.Landed; calmAt = null; }
                }
                else landedAt = null;
            }
        }
        catch (Exception ex) { Stop("平台行程失败：" + ex.GetBaseException().Message); }
    }
    private bool PositionStable(Vector3 player, DateTimeOffset now, int milliseconds)
    {
        if (landedAt == null || Math.Abs(player.Y - stablePosition.Y) > .1f
            || NavigationRules.Distance(player, stablePosition) > .25f)
        {
            stablePosition = player;
            landedAt = now;
        }
        return now - landedAt >= TimeSpan.FromMilliseconds(milliseconds);
    }

    private void IssueStep(CliffStep configured, Vector3 player, DateTimeOffset now)
    {
        var target = player + configured.Direction;
        stepOrigin = player;
        stepAt = now;
        landedAt = null;
        issued = [target];
        mesh.Move(issued.ToList());
    }
    private void Finish(string message) { Stop(message); Succeeded = true; }
    private void StopOwnMovement()
    {
        var ownRoute = issued;
        issued = [];
        if (ownRoute.Count > 0 && NavigationRules.OwnsRoute(mesh.Route, ownRoute)) mesh.Stop();
    }
    public void Stop(string message = "已停止平台行程。")
    {
        // Invalidate the session before cancellation callbacks or optional providers can throw.
        Active = Succeeded = false; Status = message;
        var cancellation = cancel; cancel = null;
        var pending = path; path = null;
        var releaseCombat = fighting;
        var releaseWalk = directed && entry;
        step = null;
        entry = false;
        fighting = false; dismounts = 0; nextDismount = default; fightAt = calmAt = landedAt = null;
        var errors = new List<string>();
        if (pending != null) _ = pending.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        if (cancellation != null)
        {
            Cleanup(cancellation.Cancel, "取消平台查询失败：");
            Cleanup(cancellation.Dispose, "释放平台查询失败：");
        }
        Cleanup(StopOwnMovement, "停止自有导航失败：");
        if (releaseWalk) Cleanup(() => walkMode?.Set(this, false), "恢复步态失败：");
        if (releaseCombat)
            Cleanup(() =>
            {
                // The combat adapter keeps its pending restore state and retries independently.
                if (combat?.EndCrystalCombat(this) == false) errors.Add("战斗设置等待恢复。");
            }, "释放崖边战斗控制失败：");
        if (errors.Count > 0) Status = message + " " + string.Join(" ", errors);

        void Cleanup(Action action, string failure)
        {
            try { action(); }
            catch (Exception ex) { errors.Add(failure + ex.GetBaseException().Message); }
        }
    }
    public void Dispose() => Stop();
}
