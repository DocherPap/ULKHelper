using System.Numerics;

namespace ULKHelper.Automation;

internal sealed record EncounterObservation(ArrivalFate? Fate, bool Ended = false);
internal interface IFellingCombat
{
    string? Error => null;
    string? PrepareStart() => CheckReady();
    string? CheckReady();
    bool Target(ulong bossId);
    void SetBossMagiaAttack() { }
    bool Sync(ushort fateId);
    bool Enable();
    bool Enable(byte? role) => Enable();
    bool PrepareTravel() => true;
    bool SetApproachMovement(bool navigating) => true;
    bool EnableCleanupRotation() => false;
    bool Disable();
    bool Healthy { get; }
}

// Explicitly enabled session. New coordinates are coalesced while fighting, never interrupt combat.
internal sealed class FellingFollowHelper(IslandTravelHelper travel, INavigationMesh mesh, IArrivalActions mounts, IFellingCombat combat) : IDisposable
{
    private readonly DestinationNavigationHelper approach = new(mesh);
    private enum Phase { Waiting, Travel, BossTravel, UnspawnedTravel, UnspawnedWait, LeaderWait, CoordinateWait, WaitApproach, Prepare, Engage, Fight, Remount, ReturnCamp, Park, Standby, Retry }
    private Phase phase;
    private WorldContext context;
    private MapDestination? pending, goal, last;
    private FateEntry? pendingFate;
    private ushort? goalFate;
    private DateTimeOffset sessionAt, phaseAt, nextAction, missingAt;
    private int attempts;
    private (ushort Id, int Start)? encounter;
    private bool pulled, magiaAttempted;
    private bool repeat, initialSearch, eatAvailable;
    private bool navigationOnly, navigationMount, navigationCrystals;
    private bool bossApproached;
    private Vector3? waitingBoss;
    private float waitingDistance;
    private bool? waitingSync;
    private DateTimeOffset nextWaitAdjustment;
    private string? lastAction;
    private IslandCrystal? standbyCrystal;
    private bool parkStarted;
    private bool coordinateWaitReached;
    private Vector3? standbyAnchor;
    private DateTimeOffset retryAt;
    private int retryCount;
    private MapDestination? retryGoal;
    private string? retryReason;
    private bool leaderHold, userPaused, fateLocked;
    private DateTimeOffset leaderWaitResumeAt;
    private DateTimeOffset leaderWaitRetryAt;
    private bool leaderReplanning;
    private DateTimeOffset? leaderMissingSince;
    private DateTimeOffset idleUntil;
    private Phase resumePhase;
    private string pauseReason = "";
    private bool WaitingForFate(Phase current) => !navigationOnly && encounter != null
        && current is Phase.Travel or Phase.BossTravel or Phase.WaitApproach or Phase.Prepare;
    public void WaitForLeader()
    {
        if (!Following) return;
        leaderHold = true;
        leaderMissingSince = null;
        attempts = 0; lastAction = null;
        pending = null; pendingFate = null; initialSearch = false;
        if (phase == Phase.Retry) phase = Phase.Waiting;
    }
    private readonly Dictionary<ushort, int> finishedFates = new();
    public bool Active { get; private set; }
    public bool Following => Active && repeat;
    public bool NavigatingFate => Active && navigationOnly;
    public bool CleaningAfterFate => Active && phase == Phase.Remount;
    public bool Transferring => Active && travel.Transferring;
    public bool Interacting => Active && travel.Interacting;
    private bool InspectPendingFate => !repeat && !navigationOnly && phase == Phase.Waiting && pendingFate != null;
    public MapDestination? Goal => InspectPendingFate ? pending : goal;
    public ushort? FateId => InspectPendingFate ? pendingFate?.Id : encounter?.Id ?? goalFate;
    public string Status { get; private set; } = "尚未开始跟随伐木。";
    public bool Start(WorldContext world, DateTimeOffset now, bool repeatFollowing = true)
    {
        Stop();
        if (world.Territory is not (732 or 763 or 795 or 827)) { Status = "请先进入优雷卡岛内。"; return false; }
        var error = combat.PrepareStart();
        if (error != null) { Status = error; return false; }
        if (!combat.PrepareTravel()) { Stop(combat.Error ?? "无法调整行路期间的BossMod移动。"); return false; }
        repeat = repeatFollowing; initialSearch = repeatFollowing; lastAction = null; finishedFates.Clear(); context = world; sessionAt = phaseAt = now; phase = Phase.Waiting; Active = true;
        Status = repeat ? "正在查找最近的活动 NM，或前往最近水晶待机。" : "等待本次目的地。"; return true;
    }
    public bool StartCrystalStandby(WorldContext world, Vector3 player, DateTimeOffset now)
    {
        if (Active) return false;
        repeat = initialSearch = false;
        context = world;
        sessionAt = now;
        Active = true;
        Park(player, now);
        return Active;
    }
    public bool StartEating(WorldContext world, FateEntry fate, DateTimeOffset now)
    {
        if (!Start(world, now, repeatFollowing: false)) return false;
        if (!NavigationRules.Finite(fate.Position)) { Stop("FATE 目的地无效。"); return false; }
        eatAvailable = true;
        QueueEating(fate);
        return true;
    }

    private void QueueEating(FateEntry fate)
    {
        last = pending = new(context.Territory, context.Map, fate.Position, fate.Name, fate.Id);
        pendingFate = fate;
        phase = Phase.Waiting;
        Status = $"准备前往 {fate.Name}，等待开怪。";
    }
    public void StartFateNavigation(WorldContext world, MapDestination destination, FateEntry fate, DateTimeOffset now,
        bool summonMount, bool useCrystals)
    {
        Stop();
        repeat = initialSearch = false;
        navigationOnly = true;
        navigationMount = summonMount;
        navigationCrystals = useCrystals;
        finishedFates.Clear();
        context = world;
        sessionAt = phaseAt = now;
        phase = Phase.Waiting;
        Active = true;
        Receive(destination with { FateId = fate.Id }, fate);
        if (pending == null) Stop("FATE 目的地无效。");
        else Status = $"准备前往 {fate.Name}。";
    }
    public void Receive(MapDestination destination, FateEntry? fate = null)
    {
        if (!Active || destination.Territory != context.Territory || destination.Map != context.Map
            || !NavigationRules.Finite(destination.Position)) return;
        leaderMissingSince = null;
        if (leaderHold)
        {
            leaderHold = false; last = null;
            pending = destination; pendingFate = fate;
            return;
        }
        if ((pending ?? goal ?? last) is { } previous && NavigationRules.SameDestination(previous, destination)) return;
        last = pending = destination;
        pendingFate = fate;
        retryCount = 0; retryAt = default;
        if (phase == Phase.Retry) phase = Phase.Waiting;
    }
    public bool StartAtBoss(WorldContext world, MapDestination destination, ArrivalFate fate, Vector3 boss,
        Vector3 player, DateTimeOffset now)
    {
        if (!Start(world, now, repeatFollowing: false)) return false;
        goal = destination;
        magiaAttempted = false;
        encounter = (fate.Id, fate.StartedAt);
        bossApproached = true;
        pulled = false;
        missingAt = default;
        attempts = 0;
        nextAction = now;
        phase = Phase.WaitApproach;
        if (ArrivalRules.IsPulled(fate).Started)
        {
            pulled = true;
            phase = Phase.Prepare;
            Status = "已检测到开怪，准备接管战斗。";
            return true;
        }
        if (fate.NeedsSync == null)
        {
            bossApproached = false; phase = Phase.Prepare;
            Status = "等待确认同步需求，再选择开怪前站位。";
            return true;
        }
        var distance = fate.WaitDistance;
        if (fate.NeedsSync == true && NavigationRules.Distance(player, boss) <= distance + 2 && Math.Abs(player.Y - boss.Y) <= 5)
        {
            phase = Phase.Prepare;
            Status = "需要同步，已在15米等待范围内，保持当前位置。";
            return true;
        }
        CaptureWaitingPosition(fate, boss, now);
        var standOff = ArrivalRules.Position(player, boss, distance);
        approach.Start(destination with { Position = standOff }, world, player, [], now, false, unknownHeight: false,
            groundFilter: point => NavigationRules.Distance(point, boss) >= distance - 1);
        if (!approach.Active) { Stop(approach.Status); return false; }
        Status = $"前往头目 {distance:0} 米处，等待开怪。";
        return true;
    }
    public void Tick(ArrivalFrame frame, bool transferScreen, IReadOnlyList<FateEntry> fates, EncounterObservation observation, DateTimeOffset now,
        bool userMoving = false, bool temporaryBusy = false, IReadOnlyList<FateEntry>? knownFates = null, ulong cleanupTarget = 0,
        Vector3? leaderPosition = null)
    {
        if (!Active) return;
        try
        {
            if (frame.World != context || !frame.Safe && !temporaryBusy && !(Transferring && transferScreen)) { Stop("角色状态或地图变化，跟随已停止。"); return; }
            if (now - sessionAt >= TimeSpan.FromHours(2)) { Stop("本次跟随达到2小时上限。"); return; }
            var externalNavigation = repeat && !travel.Active && !approach.Active && !leaderReplanning && (mesh.Busy || mesh.Route.Count > 0);
            if (repeat && !Transferring && (userMoving || temporaryBusy || externalNavigation || frame.InCombat && !frame.Mounted
                && !travel.HandlingCliff && !WaitingForFate(phase) && phase is not (Phase.Fight or Phase.Engage or Phase.Remount)))
            {
                if (!userPaused)
                {
                    pauseReason = userMoving ? "检测到移动输入" : temporaryBusy ? "角色暂不可操作"
                        : externalNavigation ? "检测到其他导航" : "进入手动战斗";
                    resumePhase = phase; userPaused = true;
                    travel.Stop(); approach.Stop(); combat.Disable();
                }
                idleUntil = now.AddSeconds(2);
            }
            if (userPaused)
            {
                var manualCombat = frame.InCombat && !frame.Mounted && !WaitingForFate(resumePhase)
                    && resumePhase is not (Phase.Fight or Phase.Engage);
                if (manualCombat || frame.Casting) idleUntil = now.AddSeconds(2);
                if (userMoving || temporaryBusy || externalNavigation || manualCombat || frame.Casting || now < idleUntil)
                { Status = $"跟车暂停：{pauseReason}；空闲2秒后继续。"; return; }
                userPaused = false; phaseAt = nextAction = now; attempts = 0;
                if (fateLocked && resumePhase is Phase.Travel or Phase.BossTravel or Phase.WaitApproach)
                { phase = Phase.Prepare; bossApproached = false; }
                else if (resumePhase is Phase.Travel or Phase.BossTravel or Phase.UnspawnedTravel or Phase.WaitApproach && goal != null && pending == null)
                { pending = goal with { FateId = goalFate }; phase = Phase.Waiting; }
                else if (resumePhase == Phase.Park) { parkStarted = false; }
                else if (resumePhase is Phase.Fight or Phase.Engage) phase = Phase.Prepare;
            }
            if (phase == Phase.Retry)
            {
                if (pending != null) phase = Phase.Waiting;
                else if (now < retryAt) { Status = $"导航暂不可用，等待重试：{retryReason}"; return; }
                else
                {
                    if (retryCount >= 3)
                    {
                        retryCount = 0; last = null; retryGoal = null; Park(frame.Player, now); return;
                    }
                    else { pending = retryGoal is { } retry ? retry with { FateId = goalFate } : null; phase = Phase.Waiting; }
                }
            }
            if (leaderHold && !fateLocked && !Transferring && (!frame.InCombat || frame.Mounted)
                && phase is not (Phase.Remount or Phase.Fight or Phase.Engage or Phase.LeaderWait))
            {
                travel.Stop(); approach.Stop(); goal = last = null; goalFate = null; encounter = null;
                leaderWaitResumeAt = default; phase = Phase.LeaderWait;
            }
            if (initialSearch && (!frame.InCombat || frame.Mounted) && !frame.Casting)
            {
                initialSearch = false;
                if (pending == null)
                {
                    var nearest = NearestAvailableFate(frame.Player, fates);
                    if (nearest != null)
                        Receive(new(context.Territory, context.Map, nearest.Position, nearest.Name), nearest);
                    else Park(frame.Player, now);
                }
            }
            if (!fateLocked && pending != null && (navigationOnly || !frame.InCombat || frame.Mounted) && !Transferring
                && phase is Phase.Waiting or Phase.Travel or Phase.BossTravel or Phase.UnspawnedTravel or Phase.UnspawnedWait
                    or Phase.WaitApproach or Phase.Prepare or Phase.CoordinateWait or Phase.Park or Phase.Standby or Phase.LeaderWait)
            {
                if (!navigationOnly)
                {
                    if (!combat.Disable()) { Stop("未能关闭上一场战斗控制。"); return; }
                    if (combat.CheckReady() is { } error) { Stop(error); return; }
                    if (!combat.PrepareTravel()) { Stop(combat.Error ?? "无法调整行路期间的BossMod移动。"); return; }
                }
                var next = pending; pending = null;
                magiaAttempted = false;
                travel.Stop(); approach.Stop(); goal = next;
                encounter = null; pulled = false; attempts = 0; missingAt = default; phaseAt = now;
                bossApproached = false;
                var selected = pendingFate;
                var pendingSelection = selected != null;
                pendingFate = null;
                selected ??= next.FateId is { } exact
                    ? (knownFates ?? []).Concat(fates).FirstOrDefault(f => f.Id == exact)
                    : NavigationRules.FindFate(next.Position, knownFates ?? fates, 150);
                goalFate = selected?.Id ?? next.FateId;
                var platform = context.Territory == PagosCliffRoutes.Territory ? PagosCliffRoutes.ForFate(goalFate) : null;
                if (platform != null) goal = next = next with { FateId = goalFate, Position = selected?.Position ?? next.Position };
                var live = goalFate is { } id ? LiveFate(id, fates) : null;
                if (!repeat && !navigationOnly && pendingSelection && live == null)
                { Stop("选中的 NM 已结束或无法确认。"); return; }
                if (!repeat && !navigationOnly && live != null && (platform == null || platform.Contains(frame.Player)) && LoadedBoss(observation.Fate, live.Id, live.StartedAt) is { } knownBoss)
                {
                    encounter = (live.Id, live.StartedAt);
                    goal = next with { Position = live.Position };
                    WaitAtLoadedBoss(frame, observation.Fate!, knownBoss, now);
                    return;
                }
                if (selected != null && live == null)
                {
                    if (repeat)
                    {
                        // Keep the leader's original coordinate; the known centre only identifies the NM.
                        phase = Phase.UnspawnedTravel;
                        travel.Start(goal!, context, frame.Player, [], now, summonMount: true, waitWithoutFate: false,
                            unknownHeight: true, preferCrystals: true);
                    }
                    else
                    {
                        goal = next with { Position = selected.Position, Label = selected.Name };
                        phase = Phase.UnspawnedTravel;
                        travel.StartUnspawnedFate(goal, context, frame.Player, now, !navigationOnly || navigationMount,
                            !navigationOnly || navigationCrystals);
                    }
                }
                else BeginFateTravel(frame, live, now);
                observation = new(null);
                if (!travel.Active) { RetryFollowing(travel.Status, now); return; }
            }
            if (!navigationOnly && !Transferring && !travel.HandlingPlatform && observation.Fate is { } opening
                && encounter is { } expected && opening.Id == expected.Id
                && (expected.Start <= 0 || opening.StartedAt <= 0 || opening.StartedAt == expected.Start)
                && (phase is Phase.BossTravel or Phase.WaitApproach || phase == Phase.Travel && opening.BossPosition != null)
                && ArrivalRules.IsPulled(opening).Started)
            {
                // Cancel the waiting route before ticking it: it may point away from an already engaged boss.
                travel.Stop(); approach.Stop(); pulled = bossApproached = true;
                phase = Phase.Prepare; phaseAt = nextAction = now; attempts = 0;
            }
            if (!navigationOnly && (phase is Phase.BossTravel or Phase.WaitApproach)
                && observation.Fate is { BossPosition: { } currentBoss } currentWait && now >= nextWaitAdjustment
                && (currentWait.NeedsSync != waitingSync || currentWait.NeedsSync == false
                    && (waitingBoss is not { } previousBoss || NavigationRules.Distance(previousBoss, currentBoss) > 2
                        || Math.Abs(waitingDistance - currentWait.WaitDistance) > .5f)))
            {
                travel.Stop(); approach.Stop(); bossApproached = false; phase = Phase.Prepare;
            }
            if (phase == Phase.CoordinateWait) { TickCoordinateWait(frame, fates, now); return; }
            if (phase == Phase.ReturnCamp)
            {
                travel.Tick(frame.World, frame.Player, frame.Safe, transferScreen, frame.Mounted, frame.Casting, [], now, frame.InCombat);
                if (travel.Active) Status = $"返回营地：{travel.Status}";
                else Stop(travel.TakeArrival() != null ? "本岛暂无其他活动 FATE，已返回营地。" : $"返回营地失败：{travel.Status}");
                return;
            }
            if (phase == Phase.LeaderWait) { TickLeaderWait(frame, fates, leaderPosition, now); return; }
            if (phase == Phase.BossTravel)
            {
                if (observation.Ended) { Finish(now); RemountImmediately(frame, now); return; }
                travel.Tick(frame.World, frame.Player, frame.Safe, transferScreen, frame.Mounted, frame.Casting, [], now, frame.InCombat);
                Status = travel.Status;
                if (travel.Active) return;
                if (travel.TakeArrival() == null) { RetryFollowing(travel.Status, now); return; }
                fateLocked = repeat;
                bossApproached = true; phase = Phase.Prepare; phaseAt = nextAction = now; attempts = 0;
            }
            if (phase is Phase.Park or Phase.Standby) { TickPark(frame, now); return; }
            if (phase == Phase.Waiting) return;
            if (phase is Phase.UnspawnedTravel or Phase.UnspawnedWait)
            {
                if (!Transferring && frame.Safe && goalFate is { } id && LiveFate(id, fates) is { } spawned)
                {
                    travel.Stop();
                    if (mesh.Busy) { Status = "FATE 已刷新，等待旧路线释放。"; return; }
                    BeginFateTravel(frame, spawned, now);
                    if (!travel.Active) RetryFollowing(travel.Status, now);
                    return;
                }
                Status = repeat ? "已到达车头坐标，等待当前 FATE 刷新；新目标留待下一程。" : $"等待 {goal!.Label} 刷新（中心约 50 米）。";
                if (phase == Phase.UnspawnedWait)
                {
                    if (now - phaseAt >= TimeSpan.FromMinutes(5)) RetryFollowing("等待目标 FATE 刷新超时。", now);
                    return;
                }
                travel.Tick(frame.World, frame.Player, frame.Safe, transferScreen, frame.Mounted, frame.Casting, [], now, frame.InCombat);
                if (travel.Active) { Status = repeat ? $"前往车头坐标 · {travel.Status}" : $"前往 {goal!.Label} 中心约 50 米 · {travel.Status}"; return; }
                if (travel.TakeArrival() == null) { RetryFollowing(travel.Status, now); return; }
                if (!repeat) { Stop($"已在 {goal!.Label} 中心约 50 米处停下。"); return; }
                phase = Phase.UnspawnedWait; phaseAt = now;
                fateLocked = repeat;
                return;
            }
            if (phase == Phase.WaitApproach)
            {
                if (observation.Ended)
                {
                    if (navigationOnly) Stop("目标 FATE 已结束。");
                    else { Finish(now); RemountImmediately(frame, now); }
                    return;
                }
                if (!navigationOnly && observation.Fate is { } waiting && ArrivalRules.IsPulled(waiting).Started)
                    approach.Stop();
                else
                {
                    approach.Tick(frame.World, frame.Player, frame.Safe, [], now);
                    if (approach.Active) return;
                    if (approach.TakeArrival() == null) { RetryFollowing(approach.Status, now); return; }
                }
                if (navigationOnly) { Stop("已到达 FATE 头目附近。"); return; }
                fateLocked = repeat;
                phase = Phase.Prepare; phaseAt = nextAction = now; attempts = 0;
            }
            if (phase == Phase.Travel)
            {
                if (encounter == null && FreshFate(goal!, fates) is { } near) encounter = (near.Id, near.StartedAt);
                if (!travel.Transferring && !travel.HandlingPlatform && encounter is { } known && observation.Fate is { } nearby
                    && LoadedBoss(nearby, known.Id, known.Start) is { } boss
                    && (!repeat && !navigationOnly || NavigationRules.Distance(frame.Player, goal!.Position) <= Math.Max(50, nearby.WaitDistance + 20)))
                {
                    if (!navigationOnly) WaitAtLoadedBoss(frame, nearby, boss, now);
                    else ApproachBoss(frame with { Fate = nearby }, boss, nearby.WaitDistance, now);
                    return;
                }
                var activeFate = navigationOnly && goalFate is { } id ? LiveFate(id, fates) : null;
                travel.Tick(frame.World, frame.Player, frame.Safe, transferScreen, frame.Mounted, frame.Casting,
                    activeFate == null ? [] : [activeFate], now, frame.InCombat);
                Status = travel.Status;
                if (travel.Active) return;
                if (travel.TakeArrival() == null) { RetryFollowing(travel.Status, now); return; }
                if (navigationOnly) { Stop("已到达 FATE 附近。"); return; }
                if (encounter == null)
                {
                    if (!repeat) { Stop("已到达车头坐标。"); return; }
                    coordinateWaitReached = false;
                    phase = Phase.CoordinateWait; phaseAt = nextAction = now;
                    TickCoordinateWait(frame, fates, now);
                    return;
                }
                fateLocked = repeat;
                phase = Phase.Prepare; phaseAt = nextAction = now; attempts = 0;
            }
            if (phase == Phase.Remount)
            {
                if (frame.InCombat)
                {
                    phaseAt = now;
                    if (!frame.Mounted && !frame.Casting && cleanupTarget != 0
                        && combat.Target(cleanupTarget) && combat.EnableCleanupRotation())
                        Status = "FATE 已结束，RSR Manual 正在清理仇恨列表中的非 FATE 怪。";
                    else
                    {
                        combat.Disable();
                        Status = "已释放本次自动输出，等待脱战。";
                    }
                    return;
                }
                if (!combat.Disable()) { Status = "等待释放本次战斗控制。"; return; }
                if (now - phaseAt > TimeSpan.FromSeconds(40)) { Stop("战后无法召唤坐骑，跟随已停止。"); return; }
                if (frame.Casting) { Status = "本次战斗控制已释放，等待读条结束后上坐骑。"; return; }
                if (frame.Mounted)
                {
                    if (eatAvailable) { ContinueEating(frame, fates, now); return; }
                    if (!repeat) { Stop("本次战斗已结束并上坐骑。"); return; }
                    fateLocked = false;
                    if (leaderHold) { phase = Phase.Waiting; return; }
                    goal = null; goalFate = null; encounter = null;
                    leaderWaitResumeAt = default;
                    leaderMissingSince = null;
                    phase = pending != null ? Phase.Waiting : Phase.LeaderWait;
                    return;
                }
                Act(mounts.Mount, "召唤所选坐骑", now); return;
            }
            if (observation.Ended && encounter != null) { Finish(now); RemountImmediately(frame, now); return; }
            var fate = observation.Fate;
            if (phase == Phase.Prepare && fate != null && !pulled && !ArrivalRules.IsPulled(fate).Started
                && AdjustWaitingPosition(frame, fate, now)) return;
            if (phase == Phase.Prepare && frame.Mounted && !frame.Casting)
            {
                if (fate != null && (pulled || ArrivalRules.IsPulled(fate).Started) && fate.BossId != 0 && fate.BossTargetable)
                    combat.Target(fate.BossId);
                approach.Stop(); Act(mounts.Dismount, "下坐骑", now); return;
            }
            if (fate == null)
            {
                if (phase == Phase.Engage) { approach.Stop(); phase = Phase.Fight; }
                if (phase == Phase.Fight)
                {
                    combat.Disable();
                    if (missingAt == default) missingAt = now;
                    if (!frame.InCombat && now - missingAt >= TimeSpan.FromSeconds(5)) { Finish(now); return; }
                    if (encounter is { } missing && LiveFate(missing.Id, fates) == null
                        && now - missingAt >= TimeSpan.FromSeconds(5))
                    {
                        Finish(now, confirmed: false);
                        return;
                    }
                    if (now - missingAt >= TimeSpan.FromSeconds(15)) { Stop("目标事件不可见，已关闭战斗控制。"); return; }
                }
                else if (now - phaseAt > TimeSpan.FromMinutes(5)) Stop("等待NM超时。");
                Status = "等待目的地附近的目标NM。"; return;
            }
            missingAt = default;
            if (encounter is { } bound && (bound.Id != fate.Id || bound.Start > 0 && fate.StartedAt > 0 && bound.Start != fate.StartedAt))
            { Stop("目标NM场次变化。"); return; }
            encounter = (fate.Id, fate.StartedAt > 0 ? fate.StartedAt : encounter?.Start ?? 0);
            if (fate.BossId != 0 && !fate.BossAlive) { Finish(now); RemountImmediately(frame, now); return; }
            if (phase == Phase.Fight && now - phaseAt > TimeSpan.FromMinutes(20)) { Stop("单场战斗超过20分钟。"); return; }
            if (phase == Phase.Engage)
            {
                if (now - phaseAt > TimeSpan.FromMinutes(5)) { Stop("开怪后接近头目超时。"); return; }
                if (frame.Mounted || fate.NeedsSync == null || fate.NeedsSync == true && !fate.Synced
                    || fate.BossId == 0 || !fate.BossTargetable)
                {
                    approach.Stop(); combat.Disable(); phase = Phase.Prepare; phaseAt = nextAction = now; attempts = 0; return;
                }
                if (!combat.Healthy && !combat.Enable(frame.CombatRole)) { Stop(combat.Error ?? "无法调整接近头目的战斗控制。"); return; }
                if (!combat.Target(fate.BossId)) { Stop("无法保持NM头目目标。"); return; }
                if (frame.InCombat && !magiaAttempted)
                {
                    magiaAttempted = true;
                    combat.SetBossMagiaAttack();
                }
                var range = ArrivalRules.CombatDistance(frame.CombatRole, fate.BossHitboxRadius);
                if (range == null) { Stop("无法确认职业的战斗距离。"); return; }
                var boss = fate.BossPosition ?? fate.Centre;
                var distance = NavigationRules.Distance(frame.Player, boss);
                if (distance <= range.Value.Max && Math.Abs(frame.Player.Y - boss.Y) <= 5)
                {
                    approach.Stop();
                    if (!combat.SetApproachMovement(false)) { Stop(combat.Error ?? "无法恢复BossMod移动。"); return; }
                    phase = Phase.Fight; phaseAt = now;
                }
                else
                {
                    approach.Tick(context, frame.Player, frame.Safe, [], now);
                    Status = "RSR 和 BM/BMR 已启用，正在调整职业战斗距离。";
                    if (approach.Active) return;
                    if (approach.TakeArrival() == null) { combat.Disable(); RetryFollowing(approach.Status, now); return; }
                    if (!combat.SetApproachMovement(false)) { Stop(combat.Error ?? "无法恢复BossMod移动。"); return; }
                    phase = Phase.Fight; phaseAt = now;
                }
            }
            if (phase == Phase.Prepare)
            {
                if (now - phaseAt > TimeSpan.FromMinutes(5)) { Stop("准备战斗超过5分钟。"); return; }
                pulled |= ArrivalRules.IsPulled(fate).Started;
                if (pulled && fate.BossId != 0 && fate.BossTargetable && !combat.Target(fate.BossId)) { Stop("无法锁定NM头目。"); return; }
                if (frame.Casting) return;
                if (frame.Mounted) { approach.Stop(); Act(mounts.Dismount, "下坐骑", now); return; }
                if (!pulled) { Status = "已到达并下坐骑，等待NM开怪。"; return; }
                if (fate.NeedsSync == null) { Status = "等待确认等级同步需求。"; return; }
                if (fate.NeedsSync.Value && !fate.Synced)
                { Act(() => combat.Sync(fate.Id), "等级同步", now); return; }
                if (fate.BossId == 0 || !fate.BossTargetable) { Status = "等待确认可选中的NM头目。"; return; }
                var range = ArrivalRules.CombatDistance(frame.CombatRole, fate.BossHitboxRadius);
                if (range == null) { Status = "等待确认职业的战斗距离。"; return; }
                if (!combat.Target(fate.BossId)) { Stop("无法锁定NM头目。"); return; }
                approach.Stop();
                if (!combat.Enable(frame.CombatRole)) { Stop(combat.Error ?? "自动循环或BossMod未能开启。"); return; }
                var boss = fate.BossPosition ?? fate.Centre;
                var distance = NavigationRules.Distance(frame.Player, boss);
                if (distance > range.Value.Max || Math.Abs(frame.Player.Y - boss.Y) > 5)
                {
                    if (!combat.SetApproachMovement(true)) { Stop(combat.Error ?? "无法协调BossMod与接近导航。"); return; }
                    approach.Start(goal! with { Position = ArrivalRules.Position(frame.Player, boss, range.Value.Target) }, context,
                        frame.Player, [], now, false, arrivalRadius: .5f, unknownHeight: false,
                        verifiedEndpointTolerance: .5f,
                        groundFilter: p => NavigationRules.Distance(p, boss) >= range.Value.Min
                            && NavigationRules.Distance(p, boss) <= range.Value.Max && Math.Abs(p.Y - boss.Y) <= 5);
                    if (!approach.Active) { combat.Disable(); RetryFollowing(approach.Status, now); return; }
                    phase = Phase.Engage; phaseAt = now;
                    Status = "RSR 和 BM/BMR 已启用，正在调整职业战斗距离。"; return;
                }
                phase = Phase.Fight; phaseAt = now; Status = "正在战斗，持续锁定NM头目。"; return;
            }
            if (phase == Phase.Fight)
            {
                if (frame.Mounted || fate.NeedsSync == null || fate.NeedsSync == true && !fate.Synced)
                {
                    combat.Disable(); phase = Phase.Prepare; phaseAt = nextAction = now; attempts = 0; return;
                }
                if (!combat.Healthy)
                {
                    if (!combat.Enable(frame.CombatRole)) { Stop(combat.Error ?? "无法调整当前战斗插件开关。"); return; }
                }
                if (fate.BossId == 0 || !fate.BossTargetable) { combat.Disable(); phase = Phase.Prepare; phaseAt = now; return; }
                if (!combat.Target(fate.BossId)) { Stop("无法保持NM头目目标。"); return; }
                if (frame.InCombat && !magiaAttempted)
                {
                    magiaAttempted = true;
                    combat.SetBossMagiaAttack();
                }
            }
        }
        catch (Exception ex) { Stop("跟随失败：" + ex.Message); }
    }
    private void RetryFollowing(string reason, DateTimeOffset now)
    {
        if (!repeat) { Stop(reason); return; }
        travel.Stop(); approach.Stop();
        fateLocked = false;
        if (pending != null) { phase = Phase.Waiting; return; }
        if (retryGoal != goal) { retryCount = 0; retryGoal = goal; }
        retryCount++;
        retryReason = reason; retryAt = now.AddSeconds(10 * retryCount);
        phase = Phase.Retry;
        Status = "导航暂不可用，保留跟车并等待重试：" + reason;
    }
    private void Act(Func<bool> action, string label, DateTimeOffset now)
    {
        if (lastAction != label) { attempts = 0; nextAction = now; lastAction = label; }
        if (now < nextAction) return;
        if (attempts++ >= 3) { Stop(label + "失败，已停止跟随。"); return; }
        nextAction = now.AddSeconds(3); action(); Status = "等待" + label + "完成。";
    }
    private void Finish(DateTimeOffset now, bool confirmed = true)
    {
        if (confirmed && encounter is { } ended) finishedFates[ended.Id] = ended.Start;
        fateLocked = repeat;
        approach.Stop(); combat.Disable(); phase = Phase.Remount; phaseAt = nextAction = now; attempts = 0;
        Status = confirmed ? "目标事件已结束，释放本次战斗控制并准备上坐骑。" : "目标 FATE 持续不可见，结束本次追踪并等待脱战。";
    }
    private void RemountImmediately(ArrivalFrame frame, DateTimeOffset now)
    {
        if (combat.Disable() && !frame.Mounted && !frame.InCombat && !frame.Casting)
            Act(mounts.Mount, "召唤所选坐骑", now);
    }
    private void BeginFateTravel(ArrivalFrame frame, FateEntry? live, DateTimeOffset now)
    {
        if (live != null)
        {
            encounter = (live.Id, live.StartedAt);
            goal = goal! with { Position = live.Position };
        }
        phase = Phase.Travel;
        travel.Start(goal!, context, frame.Player, navigationOnly && live != null ? [live] : [], now,
            !navigationOnly || navigationMount, !navigationOnly || navigationCrystals,
            waitWithoutFate: false, unknownHeight: live == null, preferCrystals: true);
    }

    private void ApproachBoss(ArrivalFrame frame, Vector3 boss, float distance, DateTimeOffset now)
    {
        travel.Stop();
        if (navigationOnly && NavigationRules.Distance(frame.Player, boss) <= distance && Math.Abs(frame.Player.Y - boss.Y) <= 5)
        { Stop($"已在 FATE 头目 {distance:0} 米内。"); return; }
        bossApproached = true;
        if (!navigationOnly && frame.Fate is { } waiting) CaptureWaitingPosition(waiting, boss, now);
        phase = Phase.WaitApproach;
        phaseAt = now;
        approach.Start(goal! with { Position = ArrivalRules.Position(frame.Player, boss, distance) },
            context, frame.Player, [], now, waitWithoutFate: false, unknownHeight: false,
            groundFilter: point => NavigationRules.Distance(point, boss) >= distance - 1);
        if (!approach.Active) Stop(approach.Status);
        else Status = $"前往头目 {distance:0} 米处，等待开怪。";
    }

    private static Vector3? LoadedBoss(ArrivalFate? fate, ushort id, int start) =>
        fate is { BossAlive: true, BossPosition: { } position } && fate.Id == id
        && (start == 0 || fate.StartedAt == start) && NavigationRules.Finite(position) ? position : null;

    private void WaitAtLoadedBoss(ArrivalFrame frame, ArrivalFate fate, Vector3 boss, DateTimeOffset now)
    {
        var started = ArrivalRules.IsPulled(fate).Started;
        if (started)
        {
            travel.Stop(); approach.Stop(); pulled = bossApproached = true;
            fateLocked = repeat;
            phase = Phase.Prepare; phaseAt = nextAction = now; attempts = 0;
            Status = "已检测到开怪，取消等待站位并准备接管战斗。";
            return;
        }
        if (fate.NeedsSync == null)
        {
            travel.Stop(); approach.Stop(); bossApproached = false; phase = Phase.Prepare;
            Status = "等待确认同步需求，再选择开怪前站位。";
            return;
        }
        if (fate.NeedsSync == true && NavigationRules.Distance(frame.Player, boss) <= fate.WaitDistance + 2
            && Math.Abs(frame.Player.Y - boss.Y) <= 5)
        {
            travel.Stop(); approach.Stop(); bossApproached = true; fateLocked = repeat; phase = Phase.Prepare;
            Status = "需要同步，已在15米等待范围内，保持当前位置。";
            return;
        }
        if (!frame.InCombat && (!frame.Mounted
            || NavigationRules.Distance(frame.Player, boss) > fate.WaitDistance + 3))
        {
            travel.Stop(); approach.Stop();
            var distance = fate.WaitDistance;
            CaptureWaitingPosition(fate, boss, now);
            travel.Start(goal! with { Position = ArrivalRules.Position(frame.Player, boss, distance) },
                context, frame.Player, [], now, summonMount: true, waitWithoutFate: false, unknownHeight: false,
                preferCrystals: true, groundFilter: p => NavigationRules.Distance(p, boss) >= distance - 1);
            if (!travel.Active) { RetryFollowing(travel.Status, now); return; }
            phase = Phase.BossTravel; phaseAt = now;
            Status = "已加载头目，使用共用坐骑行程前往等待位置。";
            return;
        }
        ApproachBoss(frame with { Fate = fate }, boss, fate.WaitDistance, now);
    }
    private void CaptureWaitingPosition(ArrivalFate fate, Vector3 boss, DateTimeOffset now)
    {
        waitingBoss = boss; waitingDistance = fate.WaitDistance; waitingSync = fate.NeedsSync;
        nextWaitAdjustment = now.AddSeconds(2);
    }
    private bool AdjustWaitingPosition(ArrivalFrame frame, ArrivalFate fate, DateTimeOffset now)
    {
        if (fate.NeedsSync == null)
        { Status = "等待确认同步需求，再选择开怪前站位。"; return true; }
        if (fate.BossPosition is not { } boss || frame.Casting) return false;
        if (bossApproached && (fate.NeedsSync == true || now < nextWaitAdjustment)) return false;
        var distance = NavigationRules.Distance(frame.Player, boss);
        if ((fate.NeedsSync == true ? distance <= fate.WaitDistance + 2 : Math.Abs(distance - fate.WaitDistance) <= 2)
            && Math.Abs(frame.Player.Y - boss.Y) <= 5)
        { bossApproached = true; return false; }
        // Sync-required waiting is positioned once. Unsynced waiting follows the level-based ring.
        ApproachBoss(frame with { Fate = fate }, boss, fate.WaitDistance, now);
        return true;
    }
    private static Vector3 RandomWaitingPoint(Vector3 centre)
    {
        var angle = Random.Shared.NextSingle() * MathF.Tau;
        var radius = MathF.Sqrt(Random.Shared.NextSingle()) * 10;
        return centre + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * radius;
    }
    private void TickCoordinateWait(ArrivalFrame frame, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        if (FreshFate(goal!, fates) is { } spawned)
        {
            approach.Stop();
            if (mesh.Busy) { Status = "坐标附近 FATE 已刷新，等待挂机路线释放。"; return; }
            goalFate = spawned.Id;
            BeginFateTravel(frame, spawned, now);
            if (!travel.Active) RetryFollowing(travel.Status, now);
            return;
        }
        if (coordinateWaitReached)
        {
            if (NavigationRules.Distance(frame.Player, goal!.Position) <= 10)
            { Status = "已在车头坐标10米内挂机，等待FATE或新坐标。"; return; }
            coordinateWaitReached = false; phaseAt = nextAction = now;
        }
        if (now - phaseAt >= TimeSpan.FromMinutes(5)) { Stop("前往车头坐标附近挂机点超时。"); return; }
        if (approach.Active)
        {
            approach.Tick(context, frame.Player, frame.Safe, [], now);
            if (approach.Active) { Status = "正在前往车头坐标10米内的随机挂机点。"; return; }
            coordinateWaitReached = approach.TakeArrival() != null;
            if (coordinateWaitReached) Status = "已在车头坐标10米内挂机，等待FATE或新坐标。";
            else { nextAction = now.AddSeconds(5); Status = "坐标附近挂机路径未完成，5秒后重试。"; }
            return;
        }
        if (frame.Casting || now < nextAction || mesh.Busy || mesh.Route.Count > 0) return;
        if (!frame.Mounted) { Act(mounts.Mount, "召唤所选坐骑", now); return; }
        // The trip to the flag has already resolved its unknown height. Keep the same floor.
        var centre = goal!.Position with { Y = frame.Player.Y };
        approach.Start(goal with { Position = RandomWaitingPoint(centre) }, context, frame.Player, [], now,
            waitWithoutFate: false, arrivalRadius: .5f, unknownHeight: false, verifiedEndpointTolerance: .5f,
            groundFilter: p => NavigationRules.Distance(p, centre) <= 10 && Math.Abs(p.Y - centre.Y) <= 3);
        if (approach.Active) Status = "正在寻找车头坐标10米内的可达随机挂机点。";
        else { nextAction = now.AddSeconds(5); Status = "坐标10米内暂无可达挂机点，5秒后重试。"; }
    }
    private void ContinueEating(ArrivalFrame frame, IReadOnlyList<FateEntry> fates, DateTimeOffset now)
    {
        var next = fates.Where(f => NavigationRules.Finite(f.Position) && !Same(f, encounter) && !Finished(f))
            .MinBy(f => NavigationRules.Distance(frame.Player, f.Position));
        if (next != null) { QueueEating(next); return; }
        goal = null; goalFate = null; encounter = null;
        if (!travel.StartCamp(context, frame.Player, now)) { Stop($"返回营地失败：{travel.Status}"); return; }
        phase = Phase.ReturnCamp;
        Status = "本岛暂无其他活动 FATE，返回营地。";
    }
    private FateEntry? LiveFate(ushort id, IReadOnlyList<FateEntry> fates) => fates.FirstOrDefault(f => f.Id == id && !Finished(f));
    private bool Finished(FateEntry fate) => finishedFates.TryGetValue(fate.Id, out var start)
        && (fate.StartedAt <= 0 || start <= 0 || fate.StartedAt <= start);
    private FateEntry? NearestAvailableFate(Vector3 player, IReadOnlyList<FateEntry> fates) =>
        fates.Where(f => NavigationRules.Finite(f.Position) && !Finished(f))
            .OrderBy(f => NavigationRules.Distance(player, f.Position)).ThenBy(f => f.Id).FirstOrDefault();
    private FateEntry? FreshFate(MapDestination destination, IReadOnlyList<FateEntry> fates) =>
        destination.FateId is { } id ? LiveFate(id, fates)
            : NavigationRules.FindFate(destination.Position, fates.Where(f => !Same(f, encounter) && !Finished(f)), 150);
    private static bool Same(FateEntry fate, (ushort Id, int Start)? token) => token is { } value
        && fate.Id == value.Id && (fate.StartedAt <= 0 || value.Start <= 0 || fate.StartedAt <= value.Start);
    private void TickLeaderWait(ArrivalFrame frame, IReadOnlyList<FateEntry> fates, Vector3? leaderPosition, DateTimeOffset now)
    {
        if (!leaderHold && goalFate is { } id && LiveFate(id, fates) is { } spawned)
        {
            approach.Stop();
            if (mesh.Busy) { Status = "FATE 已刷新，等待靠近车头路线释放。"; return; }
            BeginFateTravel(frame, spawned, now);
            if (!travel.Active) RetryFollowing(travel.Status, now);
            return;
        }
        // Finish the trip to the captured coordinate even if the leader moves or unloads.
        if (approach.Active)
        {
            TickLeaderApproach(frame, now);
            return;
        }
        if (now < leaderWaitResumeAt)
        { Status = "已靠近车头，原地等待5秒后再检查位置。"; return; }
        if (leaderPosition is not { } leader || !NavigationRules.Finite(leader))
        {
            if (leaderHold)
            {
                leaderMissingSince = null;
                Status = "车头要求等待：暂未加载车头位置，原地等待新坐标。"; return;
            }
            leaderMissingSince ??= now;
            if (now - leaderMissingSince.Value < TimeSpan.FromSeconds(5))
            { Status = "暂未加载车头位置，等待5秒后寻找最近活动FATE。"; return; }
            if (frame.InCombat || frame.Casting) return;
            leaderMissingSince = null;
            if (NearestAvailableFate(frame.Player, fates) is { } nearest)
            {
                Receive(new(context.Territory, context.Map, nearest.Position, nearest.Name, nearest.Id), nearest);
                phase = Phase.Waiting;
                Status = $"车头位置持续未加载，准备前往最近活动FATE：{nearest.Name}。";
            }
            else Park(frame.Player, now);
            return;
        }
        leaderMissingSince = null;
        if (NavigationRules.Distance(frame.Player, leader) <= 10 && Math.Abs(frame.Player.Y - leader.Y) <= 3)
        { Status = "已靠近车头（10米内），原地等待刷新或新坐标。"; return; }
        if (frame.InCombat && !frame.Mounted || frame.Casting) return;
        if (!frame.Mounted) { Act(mounts.Mount, "召唤所选坐骑", now); return; }
        if (now < leaderWaitRetryAt || mesh.Busy || mesh.Route.Count > 0) return;
        if (!combat.PrepareTravel()) { Stop(combat.Error ?? "无法调整靠近车头时的AI移动。"); return; }
        var point = RandomWaitingPoint(leader);
        // Direct walking only; the endpoint helper verifies ground and a complete path inside the circle.
        approach.Start(new(context.Territory, context.Map, point, "车头10米内随机等待点"),
            context, frame.Player, [], now, false, arrivalRadius: .5f, unknownHeight: false,
            verifiedEndpointTolerance: .5f,
            groundFilter: p => NavigationRules.Distance(p, leader) <= 10 && Math.Abs(p.Y - leader.Y) <= 3);
        if (!approach.Active) { leaderWaitRetryAt = now.AddSeconds(5); Status = "等待刷新：暂时无法靠近车头，稍后重试。"; return; }
        leaderWaitRetryAt = default;
        leaderReplanning = false;
        TickLeaderApproach(frame, now);
    }
    private void TickLeaderApproach(ArrivalFrame frame, DateTimeOffset now)
    {
        approach.Tick(context, frame.Player, frame.Safe, [], now);
        if (approach.Active) { Status = "等待刷新：正在前往车头10米内的随机点。"; return; }
        leaderReplanning = mesh.Busy;
        if (approach.TakeArrival() == null)
        { leaderWaitRetryAt = now.AddSeconds(5); Status = "靠近车头路线未完成，5秒后重试。"; return; }
        leaderWaitResumeAt = now.AddSeconds(5);
        Status = "已靠近车头，原地等待5秒后再检查位置。";
    }
    private void Park(Vector3 player, DateTimeOffset now)
    {
        travel.Stop(); approach.Stop();
        if (repeat && !combat.Disable()) { Stop("未能关闭战斗控制，停止水晶待机。"); return; }
        if (repeat && !combat.PrepareTravel()) { Stop(combat.Error ?? "无法调整水晶待机期间的BossMod移动。"); return; }
        standbyCrystal = IslandCrystalRoutes.Nearest(context.Territory, player);
        if (standbyCrystal == null) { Stop("未找到当前岛屿的水晶。"); return; }
        phase = Phase.Park; phaseAt = nextAction = now; attempts = 0; lastAction = null; parkStarted = false;
        standbyAnchor = null;
        goal = null; goalFate = null; encounter = null; pulled = false;
        Status = "前往最近水晶待机。";
    }
    private void TickPark(ArrivalFrame frame, DateTimeOffset now)
    {
        var live = travel.LocateCrystal(standbyCrystal!);
        if (live is { } observed && standbyAnchor is { } previous
            && Vector3.Distance(observed, previous) > 1)
        {
            travel.Stop(); parkStarted = false; phase = Phase.Park;
        }
        if (phase == Phase.Standby) { Status = "已在最近水晶附近待机，等待新NM或车头坐标。"; return; }
        if (now - phaseAt >= TimeSpan.FromMinutes(5)) { Stop("前往水晶待机超时。"); return; }
        if (!frame.Safe) return;
        if (!parkStarted)
        {
            if (frame.Casting) return;
            if (!frame.Mounted && !frame.InCombat) { Act(mounts.Mount, "召唤所选坐骑", now); return; }
            if (mesh.Busy) { Status = "等待寻路结束后规划水晶待机。"; return; }
            if (mesh.Route.Count > 0) { Stop("其他导航占用中，停止水晶待机。"); return; }
            // A high sky ray can hit a nearby hut's roof. Prefer the live crystal's floor,
            // otherwise the player's current layer, and refine when the crystal loads.
            var centre = IslandCrystalRoutes.GroundAnchor(standbyCrystal!, frame.Player, mesh, live);
            if (centre == null || !NavigationRules.Finite(centre.Value)) { Stop("水晶附近没有可行走地面。"); return; }
            // A provisional mesh lookup supplies height only. Keep the radius centred on the crystal.
            var anchor = centre.Value;
            standbyAnchor = anchor;
            travel.Start(IslandCrystalRoutes.NearCrystalDestination(context, anchor), context, frame.Player, [], now,
                summonMount: true, useCrystals: false, waitWithoutFate: false,
                arrivalRadius: .5f, unknownHeight: false, nearbyGroundRadius: 2, verifiedEndpointTolerance: .5f,
                groundSearchRadius: 2,
                groundFilter: p => IslandCrystalRoutes.NearGround(p, anchor));
            parkStarted = true;
            if (!travel.Active) { Stop(travel.Status); return; }
        }
        travel.Tick(context, frame.Player, frame.Safe, false, frame.Mounted, frame.Casting, [], now, frame.InCombat);
        if (travel.Active) { Status = "水晶待机：" + travel.Status; return; }
        if (travel.TakeArrival() == null) { Stop(travel.Status); return; }
        if (!repeat) { Stop("已到达最近水晶附近，原地待机。"); return; }
        phase = Phase.Standby; Status = "已在最近水晶附近待机，等待新NM或车头坐标。";
    }
    public void Stop(string reason = "已停止跟随伐木。")
    {
        Active = false; pending = goal = last = null; pendingFate = null; encounter = null; goalFate = null;
        navigationOnly = false;
        eatAvailable = false;
        coordinateWaitReached = false;
        waitingBoss = null; waitingDistance = 0; waitingSync = null; nextWaitAdjustment = default;
        leaderHold = userPaused = fateLocked = false; idleUntil = default;
        leaderWaitResumeAt = default;
        leaderWaitRetryAt = default;
        leaderReplanning = false;
        leaderMissingSince = null;
        retryAt = default; retryCount = 0; retryGoal = null; retryReason = null; standbyAnchor = null;
        travel.Stop(); approach.Stop(); combat.Disable(); Status = reason;
    }
    public void Dispose() { Stop(); approach.Dispose(); }
}
