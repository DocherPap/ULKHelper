using Dalamud.Bindings.ImGui;

namespace ULKHelper.Windows;

internal static class FloatingSettingsControls
{
    public static bool Draw(bool compact, ref bool sizeLocked, ref bool clickThrough, ref int transparency, Action switchWindow)
    {
        var changed = ImGui.Button(compact ? "展开完整窗口" : "切换至悬浮窗");
        if (changed) switchWindow();
        if (!compact) ImGui.SameLine();
        changed |= ImGui.Checkbox("锁定大小", ref sizeLocked);
        ImGui.SameLine();
        changed |= ImGui.Checkbox("鼠标穿透", ref clickThrough);
        if (!compact) ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Min(150, Math.Max(40, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize("透明度").X - 12)));
        changed |= ImGui.SliderInt("透明度", ref transparency, 0, 85, "%d%%");
        return changed;
    }
}
