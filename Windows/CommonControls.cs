using System.Numerics;
using Dalamud.Bindings.ImGui;
using ULKHelper.Automation;
using ULKHelper.Fates;

namespace ULKHelper.Windows;

internal static class CommonControls
{
    public static float ActionButtonHeight => ImGui.GetFrameHeight() * 1.25f;

    public static void DrawPartyOptions(IAutomationHelpers helpers)
    {
        var invite = helpers.AutoInvite;
        var accept = helpers.AutoAccept;
        if (ImGui.Checkbox("自动组队", ref invite)) helpers.SetCommonParty(true, invite);
        ImGui.SameLine();
        if (ImGui.Checkbox("自动接受组队邀请", ref accept)) helpers.SetCommonParty(false, accept);
    }

    // Called inside a table, advancing to the two communication cells.
    public static void DrawShoutButtons(IAutomationHelpers helpers, IFateMapProvider maps, float height = 0)
    {
        var snapshot = maps.Snapshot;
        var island = maps.Islands.FirstOrDefault(i => i.Territory == snapshot.CurrentTerritory);
        var point = snapshot.Elementals?.Where(p => p.Territory == island?.Territory && p.MapId == island?.MapId).MaxBy(p => p.LastSeen);
        MapDestination? destination = point != null && island != null
            ? new(island.Territory, island.MapId, MapProjection.MapToWorld(point.Position, island), "最后已知元灵") : null;
        ImGui.TableNextColumn();
        ImGui.BeginDisabled(destination == null);
        if (ImGui.Button("发送元灵坐标", new Vector2(-1, height))) helpers.RunCommon(CommonAction.Elemental, destination);
        ImGui.EndDisabled();
        ImGui.TableNextColumn();
        if (ImGui.Button("发送求救", new Vector2(-1, height))) helpers.RunCommon(CommonAction.Rescue);
    }

    public static void DrawMount(IAutomationHelpers helpers, bool compact = false)
    {
        var state = helpers.Snapshot;
        var owned = state.Mounts ?? [];
        var name = owned.FirstOrDefault(m => m.Id == state.SelectedMount)?.Name ?? "选择已拥有的坐骑";
        ImGui.BeginDisabled(state.Navigating);
        ImGui.TextUnformatted("坐骑");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(compact ? Math.Min(210, ImGui.GetContentRegionAvail().X) : Math.Min(280, ImGui.GetContentRegionAvail().X));
        if (ImGui.BeginCombo("##FollowMount", name))
        {
            foreach (var mount in owned)
            {
                ImGui.BeginDisabled(mount.Immobile);
                if (ImGui.Selectable(mount.Name + (mount.Immobile ? "（不可移动）" : "") + $"##Mount{mount.Id}", mount.Id == state.SelectedMount)) helpers.SelectMount(mount.Id);
                ImGui.EndDisabled();
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();
    }
}
