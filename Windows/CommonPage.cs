using System.Numerics;
using Dalamud.Bindings.ImGui;
using ULKHelper.Automation;
using ULKHelper.Fates;

namespace ULKHelper.Windows;

internal sealed class CommonPage(IAutomationHelpers helpers, IFateMapProvider maps)
{
    public void Draw(bool compact = false, Action? drawWindowSettings = null)
    {
        ImGui.PushStyleColor(ImGuiCol.Button, new Vector4(.95f, .58f, .61f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new Vector4(1, .69f, .71f, 1));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new Vector4(.85f, .42f, .46f, 1));
        ImGui.PushStyleColor(ImGuiCol.Text, new Vector4(.19f, .05f, .07f, 1));
        try
        {
            if (ImGui.Button("紧急停止", new Vector2(-1, ImGui.GetFrameHeight() * (compact ? 1.35f : 1.5f))))
                helpers.RunCommon(CommonAction.Emergency);
        }
        finally { ImGui.PopStyleColor(4); }
        ImGui.Dummy(new Vector2(0, compact ? 4 : 7));
        ImGui.TextWrapped("状况：" + helpers.CommonStatus);
        if (ImGui.CollapsingHeader("日志输出"))
        {
            var state = helpers.Snapshot;
            ImGui.TextWrapped(state.NavigationStatus);
            foreach (var message in state.Messages.Take(8))
                ImGui.TextWrapped($"{message.Time.ToLocalTime():HH:mm:ss} [{message.Channel}] {message.Text} · {message.Result}");
        }

        Section("悬浮窗与配置");
        drawWindowSettings?.Invoke();
        CommonControls.DrawMount(helpers, compact);

        var actionHeight = CommonControls.ActionButtonHeight;
        Section("进岛");
        if (ImGui.BeginTable("##CommonEntry", 2, ImGuiTableFlags.SizingStretchSame))
        {
            Button(compact ? "前往入口" : "自动前往入口", CommonAction.Entrance);
            ImGui.BeginDisabled(maps.Snapshot.EntryStartedAt == null);
            Button("退出当前岛屿", CommonAction.LeaveIsland);
            ImGui.EndDisabled();
            ImGui.EndTable();
        }
        if (ImGui.BeginTable("##CommonIslands", 4, ImGuiTableFlags.SizingStretchSame))
        {
            Button(compact ? "进风岛" : "进入常风之地", CommonAction.Anemos);
            Button(compact ? "进冰岛" : "进入恒冰之地", CommonAction.Pagos);
            Button(compact ? "进火岛" : "进入涌火之地", CommonAction.Pyros);
            Button(compact ? "进水岛" : "进入丰水之地", CommonAction.Hydatos);
            ImGui.EndTable();
        }
        var checkRing = helpers.CheckPagosRing;
        if (ImGui.Checkbox(compact ? "检查闪袭指环" : "进冰岛前检查闪袭指环", ref checkRing)) helpers.SetCheckPagosRing(checkRing);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("未来3小时内有薄雾且携带或装备闪袭指环时，取消自动参加恒冰之地。");
        ImGui.SameLine();
        var walkNearDragon = helpers.WalkNearPagosDragon;
        if (ImGui.Checkbox("冰龙旁自动走路", ref walkNearDragon)) helpers.SetWalkNearPagosDragon(walkNearDragon);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("在已登记冰龙位置的水平20米范围内保持走路，离圈后恢复原步态。");

        Section("岛内功能");
        if (ImGui.BeginTable("##CommonIslandActions", 3, ImGuiTableFlags.SizingStretchSame))
        {
            Button(compact ? "前往营地" : "自动前往营地", CommonAction.Camp);
            Button(compact ? "前往水晶" : "自动前往附近水晶", CommonAction.NearestCrystal);
            Button(compact ? "购买恢复药" : "自动购买恢复药", CommonAction.Potion);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("购买99个恢复药（29700金币）");
            Button(compact ? "寻路坐标" : "自动寻路坐标", CommonAction.Coordinate);
            CommonControls.DrawShoutButtons(helpers, maps, actionHeight);
            ImGui.EndTable();
        }
        CommonControls.DrawPartyOptions(helpers);

        Section("自动战斗");
        if (ImGui.BeginTable("##CommonCombat", 3, ImGuiTableFlags.SizingStretchSame))
        {
            Button("等级同步", CommonAction.Sync);
            Button("自动吃FATE", CommonAction.EatFate);
            Button("自动寻宝", CommonAction.BunnyTreasure);
            ImGui.EndTable();
        }

        void Button(string label, CommonAction action)
        {
            ImGui.TableNextColumn();
            if (ImGui.Button(label, new Vector2(-1, actionHeight))) helpers.RunCommon(action);
        }
    }

    private static void Section(string title)
    {
        ImGui.Separator();
        ImGui.TextUnformatted(title);
    }
}
