namespace ULKHelper.Commands;

internal enum PluginCommandAction
{
    Main, Mini, Hide, Common, Items, Weather, Map, Logos,
    Status, Stop, Emergency,
    Flag, Camp, Crystal, LeaderDestination, Entry,
    FateGo, FateEat, FateWait, FateSync, BunnyFind,
    FollowOn, FollowOff, LeaderTarget, LeaderClear, PlayersRefresh,
    Wind, Ice, Fire, Water, DiscordOn, DiscordOff, DiscordStop,
}

// Parsing and help share one catalog; dispatch never reads game state or starts work itself.
internal static class PluginCommands
{
    public const string HelpMessage = "优雷卡助手：/ulk 打开；/ulk help 帮助；/ulk status 状态；/ulk stop 停止；二级分组 ui/nav/fate/follow/island/bunny/dc。";
    private sealed record Command(string Group, string Name, PluginCommandAction Action, string Description, string Aliases = "");
    private static readonly Command[] Catalog =
    [
        new("ui", "main", PluginCommandAction.Main, "打开完整窗口", "full|主窗"),
        new("ui", "mini", PluginCommandAction.Mini, "切换到悬浮窗", "小窗"),
        new("ui", "hide", PluginCommandAction.Hide, "隐藏两个窗口（任务继续）", "隐藏"),
        new("ui", "common", PluginCommandAction.Common, "打开常用功能", "常用"),
        new("ui", "items", PluginCommandAction.Items, "打开物品统计", "统计"),
        new("ui", "weather", PluginCommandAction.Weather, "打开天气预报", "天气"),
        new("ui", "map", PluginCommandAction.Map, "打开地图/自动化", "auto|地图|自动化"),
        new("ui", "logos", PluginCommandAction.Logos, "打开文理技能", "文理"),
        new("nav", "flag", PluginCommandAction.Flag, "前往当前地图旗标", "坐标|旗标"),
        new("nav", "camp", PluginCommandAction.Camp, "返回本岛营地", "营地"),
        new("nav", "crystal", PluginCommandAction.Crystal, "前往最近水晶挂机", "水晶"),
        new("nav", "leader", PluginCommandAction.LeaderDestination, "前往已记录的车头坐标", "车头"),
        new("nav", "entry", PluginCommandAction.Entry, "前往黄金港罗德尼入口", "入口"),
        new("fate", "go", PluginCommandAction.FateGo, "前往旗标附近FATE", "前往"),
        new("fate", "eat", PluginCommandAction.FateEat, "吃旗标附近活动FATE（含战后清理）", "吃"),
        new("fate", "wait", PluginCommandAction.FateWait, "等待附近NM开怪", "等待"),
        new("fate", "sync", PluginCommandAction.FateSync, "提交等级同步", "同步"),
        new("bunny", "find", PluginCommandAction.BunnyFind, "有寻宝状态时完成一轮寻宝", "找宝|寻宝"),
        new("follow", "on", PluginCommandAction.FollowOn, "开始跟随已设定车头", "start|开始"),
        new("follow", "off", PluginCommandAction.FollowOff, "停止跟车", "stop|停止"),
        new("follow", "target", PluginCommandAction.LeaderTarget, "将当前玩家目标设为车头", "目标"),
        new("follow", "clear", PluginCommandAction.LeaderClear, "清除车头", "清除"),
        new("follow", "refresh", PluginCommandAction.PlayersRefresh, "刷新岛民名单", "刷新"),
        new("island", "wind", PluginCommandAction.Wind, "进入常风之地", "anemos|风|常风"),
        new("island", "ice", PluginCommandAction.Ice, "进入恒冰之地", "pagos|冰|恒冰"),
        new("island", "fire", PluginCommandAction.Fire, "进入涌火之地", "pyros|火|涌火"),
        new("island", "water", PluginCommandAction.Water, "进入丰水之地", "hydatos|水|丰水"),
        new("dc", "on", PluginCommandAction.DiscordOn, "开启Discord接入", "开启"),
        new("dc", "off", PluginCommandAction.DiscordOff, "关闭Discord接入", "关闭"),
        new("dc", "stop", PluginCommandAction.DiscordStop, "停止Discord当前任务，保留接入", "取消|停止"),
    ];
    private static readonly Dictionary<string, string> Groups = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ui"] = "ui", ["窗口"] = "ui", ["nav"] = "nav", ["导航"] = "nav", ["fate"] = "fate",
        ["follow"] = "follow", ["跟车"] = "follow", ["跟随"] = "follow", ["island"] = "island", ["进岛"] = "island",
        ["bunny"] = "bunny", ["兔子"] = "bunny", ["dc"] = "dc", ["discord"] = "dc",
    };

    public static void Execute(string arguments, Action<PluginCommandAction> dispatch, Action<string> print)
    {
        var parts = arguments.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) { dispatch(PluginCommandAction.Main); return; }
        if (IsHelp(parts[0]))
        {
            if (parts.Length == 1) PrintHelp(null, print);
            else if (parts.Length == 2 && Groups.TryGetValue(parts[1], out var helpGroup)) PrintHelp(helpGroup, print);
            else { print("用法：/ulk help [ui|nav|fate|follow|island|bunny|dc]"); }
            return;
        }
        var single = parts[0].ToLowerInvariant() switch
        {
            "open" => PluginCommandAction.Main,
            "status" or "状态" => PluginCommandAction.Status,
            "stop" or "cancel" or "停止" or "取消" => PluginCommandAction.Stop,
            "emergency" or "panic" or "急停" or "紧急停止" => PluginCommandAction.Emergency,
            "refreshplayers" => PluginCommandAction.PlayersRefresh,
            "entrance" => PluginCommandAction.Camp,
            _ => (PluginCommandAction?)null,
        };
        if (single is { } action)
        {
            if (parts.Length != 1) { print($"用法：/ulk {parts[0]}"); return; }
            dispatch(action);
            if (action == PluginCommandAction.Stop) print("已请求停止本插件任务。");
            else if (action == PluginCommandAction.Emergency) print("已请求执行紧急停止。");
            return;
        }
        if (!Groups.TryGetValue(parts[0], out var group))
        { print("未知指令。输入 /ulk help 查看分组。"); return; }
        if (parts.Length == 1 || parts.Length == 2 && IsHelp(parts[1])) { PrintHelp(group, print); return; }
        var selected = parts.Length == 2 ? Catalog.FirstOrDefault(c => c.Group == group
            && (c.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase)
                || c.Aliases.Split('|').Contains(parts[1], StringComparer.OrdinalIgnoreCase))) : null;
        if (selected == null) { print("参数不正确，未执行操作。"); PrintHelp(group, print); return; }
        dispatch(selected.Action);
        if (group != "ui") print($"已提交：{selected.Description}。输入 /ulk status 查看状态。");
    }

    private static bool IsHelp(string value) => value.Equals("help", StringComparison.OrdinalIgnoreCase)
        || value is "?" or "帮助";

    private static void PrintHelp(string? group, Action<string> print)
    {
        if (group != null)
        {
            foreach (var command in Catalog.Where(c => c.Group == group))
                print($"/ulk {command.Group} {command.Name} — {command.Description}");
            print("/ulk stop 停止本插件任务；/ulk status 查看状态。");
            return;
        }
        print("/ulk 打开窗口；/ulk status 查看状态；/ulk stop 停止任务；/ulk emergency 紧急停止。");
        foreach (var commands in Catalog.GroupBy(c => c.Group))
            print($"/ulk {commands.Key} <{string.Join('|', commands.Select(c => c.Name))}>");
        print("/ulk help <分组> 查看说明；旧 refreshplayers、entrance、discord on/off 仍可用。");
    }
}
