using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace ULKHelper.Windows;

internal static class FloatingSettingsControls
{
    public static bool Draw(bool compact, ref bool sizeLocked, ref bool clickThrough, ref int transparency, Action switchWindow)
    {
        var changed = ImGui.Button(compact ? "展开完整窗口" : "切换至悬浮窗",
            new Vector2(0, CommonControls.ActionButtonHeight));
        if (changed) switchWindow();
        ImGui.SameLine();
        changed |= ImGui.Checkbox("锁定大小", ref sizeLocked);
        ImGui.SameLine();
        changed |= ImGui.Checkbox(compact ? "穿透" : "鼠标穿透", ref clickThrough);
        ImGui.SameLine();
        var labelWidth = ImGui.CalcTextSize("透明度").X + ImGui.GetStyle().ItemInnerSpacing.X;
        ImGui.SetNextItemWidth(Math.Clamp(ImGui.GetContentRegionAvail().X - labelWidth, 1, 150));
        changed |= ImGui.SliderInt("透明度", ref transparency, 0, 85, "%d%%");
        return changed;
    }
}
