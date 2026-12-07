using System.Numerics;

namespace ULKHelper.Automation;

internal interface ICrystalCombat
{
    string? BeginCrystalCombat(object owner);
    bool EndCrystalCombat(object owner);
    string? BeginCliffCombat(object owner) => BeginCrystalCombat(owner);
    bool CliffCombatHealthy(object owner) => true;
}

internal sealed class IslandTravelHelper(INavigationMesh mesh, IIslandCrystalActions crystals, IArrivalActions mount,
    ICrystalCombat? combat = null, PagosWalkMode? walkMode = null) : IDisposable
{
    private readonly DestinationNavigationHelper walk = new(mesh);
    private readonly CliffEscapeHelper cliff = new(mesh, mount, combat, walkMode: walkMode);
    private PagosPlatform? pagosEntry;
    private bool pagosReturn, pagosPlatformFinal;
    private bool cliffAttempted;
    private MapDestination? goal, arrival;
    private CrystalRoute? route;
    private CrystalPathPlanner? planner;
    private IReadOnlyList<CrystalRoute>? measuredRoutes;
    private string? measuredDecision;
    private WorldContext context;
    private Vector3 origin;
    private Vector3? sourceAnchor;
    private DateTimeOffset started, phaseAt;
    private DateTimeOffset? crystalCombatAt;
    private enum Phase { Cliff, Plan, Mount, Source, Menu, Transfer, Direct, Final }
    private Phase phase;
    private int dismounts;
    private DateTimeOffset nextDismount;
    private bool requireMount, resumeFinal, useCrystals, waitWithoutFate;
    private bool bypassCrystalsInCombat;
    private float finalArrivalRadius;
    private bool finalUnknownHeight, preferCrystals;
    private float? verifiedFinalEndpointTolerance;
    private float finalNearbyGroundRadius;
    private float? finalGroundSearchRadius;
    private bool finalRandomGroundSearch;
    private Func<Vector3, bool>? finalGroundFilter;
    private readonly TravelMountHelper travelMount = new(mount);
    public bool Active { get; private set; }
    public bool HandlingCliff => Active && phase == Phase.Cliff;
    public bool HandlingPlatform => Active && (pagosEntry != null || pagosReturn || pagosPlatformFinal);
    public bool Transferring => Active && phase == Phase.Transfer;
    public bool Interacting => Active && phase == Phase.Menu;
    public Vector3? FailedTreasureGoal { get; private set; }
    public Vector3? LocateCrystal(IslandCrystal crystal) => crystals.Locate(crystal);
    public string Status { get; private set; } = "尚未开始导航。";
    public string? CrystalDecision { get; private set; }
    public MapDestination? TakeArrival() { var result = arrival; arrival = null; return result; }
    public bool StartCamp(WorldContext world, Vector3 player, DateTimeOffset now, bool summonMount = true)
    {
        if (Active) { Status = "请先停止当前导航。"; return false; }
        if (IslandCrystalRoutes.Entrance(world.Territory) is not { } crystal
            || IslandCrystalRoutes.CampDestination(world, player) is not { } camp)
        { Stop("未找到当前岛的入口营地。"); return false; }
        var anchor = IslandCrystalRoutes.GroundAnchor(crystal, player, mesh, crystals.Locate(crystal));
        if (anchor == null) { Stop("营地水晶附近未找到可用的地面参考。"); return false; }
        camp = camp with { Position = ArrivalRules.Position(player, anchor.Value, 7) };
        Start(camp, world, player, [], now, summonMount: summonMount, useCrystals: true,
            waitWithoutFate: false, preferCrystals: true, unknownHeight: false,
            groundFilter: point => NavigationRules.Distance(point, anchor.Value) <= 10
                && Math.Abs(point.Y - anchor.Value.Y) <= 3);
        return Active;
    }
    public void Start(MapDestination destination, WorldContext world, Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now,
        bool summonMount = false, bool useCrystals = true, bool waitWithoutFate = true, float arrivalRadius = 3,
        bool unknownHeight = true, float nearbyGroundRadius = 25, bool preferCrystals = false, Func<Vector3, bool>? groundFilter = null,
        float? verifiedEndpointTolerance = null, bool bypassCrystalsInCombat = false, float? groundSearchRadius = null,
        bool randomGroundSearch = false)
    {
        if (Active) { Status = "请先停止当前导航。"; return; }
        Stop(); CrystalDecision = null; FailedTreasureGoal = null; goal = destination; context = world; origin = player; started = now;
        if (destination.Territory != world.Territory || destination.Map != world.Map || !NavigationRules.Finite(player))
        { Stop("目的地范围无效。"); return; }
        requireMount = summonMount; this.useCrystals = useCrystals; resumeFinal = false; travelMount.Reset();
        this.bypassCrystalsInCombat = bypassCrystalsInCombat;
        this.waitWithoutFate = waitWithoutFate;
        finalArrivalRadius = arrivalRadius;
        finalUnknownHeight = unknownHeight;
        finalNearbyGroundRadius = nearbyGroundRadius;
        finalGroundSearchRadius = groundSearchRadius;
        finalRandomGroundSearch = randomGroundSearch;
        finalGroundFilter = groundFilter;
        verifiedFinalEndpointTolerance = verifiedEndpointTolerance;
        this.preferCrystals = preferCrystals;
        Active = true;
        if (PlanPagos(player, fates, now)) return;
        if (!unknownHeight && StartCliff(player, now, destination.Position)) return;
        PlanJourney(player, fates, now);
    }
    private bool PlanPagos(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now, bool fromFirstLayer = false)
    {
        if (context.Territory != PagosCliffRoutes.Territory || context.Map != PagosCliffRoutes.Map || bypassCrystalsInCombat) return false;
        var source = fromFirstLayer ? null : PagosCliffRoutes.At(player);
        var target = PagosCliffRoutes.ForFate(goal!.FateId) ?? (finalUnknownHeight ? null : PagosCliffRoutes.At(goal.Position));
        if (source == null && target == null) return false;
        if (source == target && target != null)
        {
            FinishOnPlatform(target, player, fates, now);
            return true;
        }
        if (source != null)
        {
            pagosReturn = true;
            StartPagosCliff(source.Return.Step, player, false, now);
            return true;
        }
        var drop = target!.Entry.Step;
        pagosEntry = target;
        if (useCrystals && mesh.SupportsRouteEstimates)
        {
            planner = new(mesh, context.Territory, player, drop.Approach, now, 2, knownHeight: true,
                destinationFilter: p => Vector3.Distance(p, drop.Approach) <= .5f,
                endpointTolerance: .5f, locateCrystal: crystals.Locate,
                targetCrystal: target.UpperCrystal);
            phase = Phase.Plan;
            Status = $"核对{target.Name}同侧第三层水晶与崖沿路线。";
        }
        else StartPagosCliff(drop, player, true, now);
        return true;
    }

    private void StartPagosCliff(CliffStep step, Vector3 player, bool entry, DateTimeOffset now)
    {
        if (!cliff.StartDirected(step, player, entry, requireMount, now))
        { Stop(cliff.Status); return; }
        phase = Phase.Cliff;
        Status = cliff.Status;
    }

    private void FinishOnPlatform(PagosPlatform platform, Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        pagosPlatformFinal = true;
        var filter = finalGroundFilter;
        finalGroundFilter = point => platform.Contains(point) && filter?.Invoke(point) != false;
        if (finalUnknownHeight && !platform.Contains(goal!.Position))
            goal = goal with { Position = goal.Position with { Y = platform.Return.Takeoff.Y } };
        finalUnknownHeight = false;
        verifiedFinalEndpointTolerance ??= .5f;
        Final(player, fates, now);
    }

    private void PlanJourney(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        if (useCrystals && preferCrystals && mesh.SupportsRouteEstimates)
        {
            planner = new(mesh, context.Territory, player, goal!.Position, now, finalNearbyGroundRadius,
                knownHeight: !finalUnknownHeight, destinationFilter: finalGroundFilter, endpointTolerance: verifiedFinalEndpointTolerance,
                locateCrystal: crystals.Locate);
            phase = Phase.Plan;
            Status = "正在用 vnavmesh 比较直达与水晶路线。";
            return;
        }
        StartPlannedJourney(player, fates, now);
    }
    private bool StartCliff(Vector3 player, DateTimeOffset now, Vector3? target = null)
    {
        if (cliffAttempted || bypassCrystalsInCombat || context.Territory == PagosCliffRoutes.Territory) return false;
        if (!mesh.SupportsRouteEstimates || !IslandCliffRoutes.All.Any(r => r.Territory == context.Territory
            && IslandCliffRoutes.Contains(r, player))) return false;
        var nearest = IslandCrystalRoutes.Nearest(context.Territory, player);
        var exit = target ?? (nearest == null ? null : IslandCrystalRoutes.GroundAnchor(nearest, player, mesh, crystals.Locate(nearest)));
        if (exit == null || !cliff.Start(context.Territory, player, exit.Value, requireMount, now)) return false;
        cliffAttempted = true; phase = Phase.Cliff; Status = cliff.Status; return true;
    }

    public void StartUnspawnedFate(MapDestination centre, WorldContext world, Vector3 player, DateTimeOffset now,
        bool summonMount, bool useCrystals = true)
    {
        const float distance = 50;
        var stop = PagosCliffRoutes.ForFate(centre.FateId) != null
            ? centre.Position : ArrivalRules.Position(player, centre.Position, distance);
        Start(centre with { Position = stop }, world, player, [], now, summonMount, useCrystals,
            waitWithoutFate: false, arrivalRadius: 1, preferCrystals: true,
            groundFilter: PagosCliffRoutes.ForFate(centre.FateId) != null
                ? null : p => NavigationRules.Distance(p, centre.Position) >= distance - .05f);
    }

    private CrystalRoute? ChooseRoute(Vector3 player, IslandCrystal? source = null, IReadOnlySet<uint>? available = null)
        => pagosEntry != null ? measuredRoutes?.FirstOrDefault(r => (source == null || r.Source == source)
                && (available == null || available.Contains(r.Target.PlaceNameId)))
            : measuredRoutes == null
            ? IslandCrystalRoutes.Choose(context.Territory, player, goal!.Position, source, available)
            : measuredRoutes.FirstOrDefault(r => (source == null || r.Source == source)
                && (available == null || available.Contains(r.Target.PlaceNameId)));

    private void StartPlannedJourney(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        if (useCrystals && preferCrystals
            && ChooseRoute(player) is { } nearby
            && NavigationRules.Distance(player, nearby.Source.Position) <= 3)
        {
            BeginJourney(player, fates, now);
            return;
        }
        if (requireMount) { phase = Phase.Mount; Status = "检查并召唤所选坐骑。"; return; }
        BeginJourney(player, fates, now);
    }
    private void BeginJourney(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        route = useCrystals ? ChooseRoute(player) : null;
        var estimate = measuredRoutes == null ? "平面估算" : "vnavmesh 路长";
        CrystalDecision = route == null ? $"{estimate}：未选择水晶路线，直接前往。"
            : $"{estimate}：选择岛内水晶路线 {route.Source.PlaceNameId} → {route.Target.PlaceNameId}。";
        if (measuredDecision != null) CrystalDecision += $" {measuredDecision}。起点={origin}，终点={goal!.Position}";
        if (route == null) Final(player, fates, now);
        else BeginSource(player, fates, now);
    }
    private void BeginSource(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        var source = route!.Source;
        sourceAnchor = null;
        phase = Phase.Source;
        var liveSource = crystals.Locate(source);
        if (liveSource is { } live && IslandCrystalRoutes.WithinInteractionRange(player, live))
        {
            EnterMenu(now);
            return;
        }
        var anchor = IslandCrystalRoutes.GroundAnchor(source, player, mesh, liveSource);
        if (anchor == null) { Fallback(player, fates, now, "水晶2米内没有可用的地面参考。"); return; }
        sourceAnchor = anchor;
        walk.Start(IslandCrystalRoutes.NearCrystalDestination(context, anchor.Value), context, player, [], now, false,
            arrivalRadius: .5f, unknownHeight: false, groundSearchRadius: IslandCrystalRoutes.GroundRadius,
            verifiedEndpointTolerance: .5f, groundFilter: p => IslandCrystalRoutes.NearGround(p, anchor.Value));
        if (walk.Active) Status = "前往岛内水晶。";
        else if (mesh.Ready && !mesh.Busy && mesh.Route.Count == 0) Fallback(player, fates, now, walk.Status);
        else Stop(walk.Status);
    }
    public void Tick(WorldContext world, Vector3 player, bool safe, bool transferScreen, bool mounted, bool casting,
        IReadOnlyList<FateEntry> fates, DateTimeOffset now, bool inCombat = false)
    {
        if (!Active) return;
        try
        {
            if (world != context || !safe && !(Transferring && transferScreen)) { Stop("角色或地图状态变化，已停止导航。"); return; }
            if (now - started >= TimeSpan.FromMinutes(5)) { Stop("导航超过5分钟，已停止。"); return; }
            if (phase == Phase.Cliff)
            {
                cliff.Tick(player, mounted, casting, inCombat, now); Status = cliff.Status;
                if (cliff.Active) return;
                if (!cliff.Succeeded) { Stop(cliff.Status); return; }
                origin = player;
                measuredRoutes = null; measuredDecision = null; route = null;
                if (pagosEntry is { } platform)
                {
                    pagosEntry = null;
                    if (!platform.Contains(player)) { Stop("自然落地后未进入目标平台，已停止导航。"); return; }
                    FinishOnPlatform(platform, player, fates, now);
                }
                else
                {
                    var returned = pagosReturn;
                    pagosReturn = false;
                    if (!returned) PlanJourney(player, fates, now);
                    else if (PagosCliffRoutes.At(player) != null) Stop("自然落地后仍位于悬崖平台，已停止导航。");
                    else if (!PlanPagos(player, fates, now, fromFirstLayer: true)) Final(player, fates, now);
                }
                return;
            }
            if (inCombat && bypassCrystalsInCombat && phase is (Phase.Plan or Phase.Mount or Phase.Source or Phase.Menu))
            {
                planner?.Dispose();
                planner = null;
                walk.Stop();
                if (phase == Phase.Menu) crystals.Cancel();
                useCrystals = false;
                CrystalDecision = "途中交战，直达当前线索终点。";
                phase = Phase.Direct;
                phaseAt = now;
            }
            if (phase == Phase.Direct)
            {
                if (mesh.Busy)
                {
                    Status = "等待旧路线释放，随后直达线索终点。";
                    if (now - phaseAt >= TimeSpan.FromSeconds(2)) Stop("旧路线仍在规划，无法继续前往线索终点。");
                    return;
                }
                Final(player, fates, now);
                return;
            }
            if (phase == Phase.Plan)
            {
                if (planner != null)
                {
                    try
                    {
                        if (!planner.Tick(now)) return;
                        if (planner.DestinationHasNoGround && !finalRandomGroundSearch)
                        { Stop("目的地附近没有符合条件的可站立地面。"); return; }
                        measuredRoutes = planner.Routes;
                        measuredDecision = planner.Decision;
                    }
                    catch (Exception)
                    {
                        measuredRoutes = null;
                    }
                    planner.Dispose();
                    planner = null;
                    phaseAt = now;
                }
                if (mesh.Busy)
                {
                    if (now - phaseAt >= TimeSpan.FromSeconds(2)) Stop("vnavmesh 仍在规划，已停止岛内行程。");
                    return;
                }
                if (inCombat) BeginJourney(player, fates, now);
                else StartPlannedJourney(player, fates, now);
                return;
            }
            if (phase == Phase.Mount)
            {
                if (mesh.Busy || mesh.Route.Count > 0) { Stop("其他导航占用中，停止召唤坐骑。"); return; }
                if (inCombat)
                {
                    if (resumeFinal) Final(player, fates, now);
                    else if (combat != null) BeginJourney(player, fates, now);
                    else Fallback(player, fates, now, "战斗中无法上坐骑或传送。");
                    return;
                }
                var result = travelMount.Tick(mounted, casting, inCombat, now);
                if (result == TravelMountResult.Failed) { Stop("无法召唤所选坐骑，已停止导航。"); return; }
                if (result == TravelMountResult.Mounted)
                {
                    if (resumeFinal) Final(player, fates, now);
                    else BeginJourney(player, fates, now);
                    return;
                }
                Status = "等待所选坐骑召唤完成。";
                return;
            }
            if (phase == Phase.Transfer)
            {
                if (now - phaseAt >= TimeSpan.FromSeconds(45)) { Stop("未能确认岛内传送落地，已停止。"); return; }
                if (transferScreen || !safe || casting || NavigationRules.Distance(player, route!.Target.Position) > 15) return;
                if (now - phaseAt < TimeSpan.FromSeconds(1)) return;
                PrepareFinal(player, fates, now); return;
            }
            if (phase == Phase.Source && crystals.Locate(route!.Source) is { } actual
                && IslandCrystalRoutes.WithinInteractionRange(player, actual))
            {
                if (mesh.Busy || mesh.Route.Count > 0 && !walk.OwnsMovement)
                { Stop("其他导航占用中，未打开水晶菜单。"); return; }
                walk.Stop();
                EnterMenu(now);
            }
            if (phase == Phase.Source || phase == Phase.Final)
            {
                if (phase == Phase.Source && crystals.Locate(route!.Source) is { } observed
                    && sourceAnchor is { } previous && Vector3.Distance(observed, previous) > 1)
                {
                    walk.Stop();
                    if (mesh.Busy) { Status = "等待旧水晶路线释放后校正实际位置。"; return; }
                    BeginSource(player, fates, now);
                    return;
                }
                var walkTarget = walk.Target;
                walk.Tick(world, player, safe, phase == Phase.Source ? [] : fates, now, monitorTreasureMovement: finalRandomGroundSearch);
                if (finalRandomGroundSearch && (walk.MovementStalled || phase == Phase.Final && walk.EndpointUnreachable))
                {
                    FailedTreasureGoal = walkTarget;
                    Stop(walk.Status);
                    return;
                }
                Status = phase == Phase.Source ? "前往岛内水晶：" + walk.Status : walk.Status;
                if (walk.Active) return;
                var completed = walk.TakeArrival();
                if (completed == null)
                {
                    if (phase == Phase.Source && mesh.Ready && !mesh.Busy && mesh.Route.Count == 0) Fallback(player, fates, now);
                    else if (!StartCliff(player, now)) Stop(walk.Status);
                    return;
                }
                if (phase == Phase.Final) { var reached = goal; Stop("已到达目的地。"); arrival = reached; return; }
                EnterMenu(now);
            }
            if (inCombat)
            {
                if (combat == null) { Fallback(player, fates, now, "战斗中无法使用水晶传送。"); return; }
                if (crystalCombatAt == null)
                {
                    crystals.Cancel();
                    opened = false;
                    crystalCombatAt = now;
                    if (combat.BeginCrystalCombat(this) is { } error) { Stop(error); return; }
                }
                if (now - crystalCombatAt.Value >= TimeSpan.FromSeconds(60))
                { Stop("水晶前等待脱战超过 60 秒，已停止传送。"); return; }
                Status = "正在战斗，等待脱战后传送。";
                return;
            }
            if (crystalCombatAt != null)
            {
                if (!combat!.EndCrystalCombat(this))
                { Stop("未能关闭本次开启的自动循环，已停止传送。"); return; }
                crystalCombatAt = null;
                EnterMenu(now);
                return;
            }
            if (now - phaseAt >= TimeSpan.FromSeconds(15)) { Fallback(player, fates, now, "未在15秒内取得水晶传送菜单。"); return; }
            if (casting) return;
            if (mounted)
            {
                if (now < nextDismount) return;
                if (dismounts++ >= 3) { Stop("无法下坐骑进行水晶传送。"); return; }
                nextDismount = now.AddSeconds(3); mount.Dismount(); return;
            }
            if (!opened)
            {
                if (crystals.Locate(route!.Source) is not { } liveSource)
                { Status = "已靠近水晶，等待实际水晶加载。"; return; }
                if (!IslandCrystalRoutes.WithinInteractionRange(player, liveSource))
                {
                    if (sourceReapproached) { Fallback(player, fates, now, "未进入源水晶有效交互距离。"); return; }
                    sourceReapproached = true;
                    BeginSource(player, fates, now);
                    return;
                }
            }
            var choices = crystals.Choices();
            if (choices == null)
            {
                // Only one interaction attempt: never reopen a dismissed or replaced menu.
                if (!opened)
                {
                    opened = true;
                    if (!crystals.Open(route!.Source)) Fallback(player, fates, now, crystals.Error ?? "无法与源水晶交互。");
                }
                return;
            }
            var availableRoute = ChooseRoute(origin, route!.Source, choices);
            if (availableRoute == null) { Fallback(player, fates, now, "菜单中无已解锁且有收益的目标水晶。"); return; }
            route = availableRoute;
            if (!crystals.Select(route.Target)) { Fallback(player, fates, now, "未能唯一匹配并选择传送菜单条目。"); return; }
            phase = Phase.Transfer; phaseAt = now; Status = "等待岛内水晶传送落地。";
        }
        catch (Exception ex) { Stop("岛内导航失败：" + ex.Message); }
    }
    private void EnterMenu(DateTimeOffset now)
    {
        phase = Phase.Menu; phaseAt = now; dismounts = 0; nextDismount = now;
        Status = "准备与岛内水晶交互。";
    }
    private bool opened, sourceReapproached;
    private void Fallback(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now, string reason = "源水晶路径不可达。")
    {
        CrystalDecision = reason + "回退直接前往。"; crystals.Cancel(); PrepareFinal(player, fates, now);
    }
    private void PrepareFinal(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        if (!requireMount) { Final(player, fates, now); return; }
        resumeFinal = true; travelMount.Reset(); phase = Phase.Mount; Status = "传送后检查所选坐骑。";
    }
    private void Final(Vector3 player, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        if (pagosEntry is { } platform)
        {
            StartPagosCliff(platform.Entry.Step, player, true, now);
            return;
        }
        phase = Phase.Final;
        walk.Start(goal!, context, player, fates, now, waitWithoutFate, finalArrivalRadius, finalUnknownHeight,
            nearbyGroundRadius: finalNearbyGroundRadius, groundFilter: finalGroundFilter, verifiedEndpointTolerance: verifiedFinalEndpointTolerance,
            expandGroundSearch: true, groundSearchRadius: finalGroundSearchRadius, randomGroundSearch: finalRandomGroundSearch);
        if (!walk.Active) Stop(walk.Status); else Status = walk.Status;
    }
    public void Stop(string reason = "已停止导航。")
    {
        if (crystalCombatAt != null)
        {
            combat?.EndCrystalCombat(this);
            crystalCombatAt = null;
        }
        planner?.Dispose();
        planner = null;
        measuredRoutes = null;
        measuredDecision = null;
        cliff.Stop(); cliffAttempted = false;
        pagosEntry = null; pagosReturn = pagosPlatformFinal = false;
        Active = false; arrival = null; opened = false; sourceReapproached = false; walk.Stop();
        try { crystals.Cancel(); } catch { }
        Status = reason;
    }
    public void Dispose() { Stop(); walk.Dispose(); cliff.Dispose(); }
}
