using Dalamud.Bindings.ImGui;
using ULKHelper.Automation;

namespace ULKHelper.Windows;

internal sealed class DiscordSettingsPage(IAutomationHelpers helpers)
{
    private string discordOwner = "", discordToken = "";

    public void Draw()
    {
        var discord = helpers.DiscordSnapshot;
        ImGui.TextUnformatted("Discord 远程进岛");
        if (ImGui.Button(discord.Enabled ? "关闭 Discord 接入" : "开启 Discord 接入"))
            helpers.EnableDiscord(!discord.Enabled);
        ImGui.SameLine();
        ImGui.BeginDisabled(!discord.Active);
        if (ImGui.Button("停止 Discord 任务")) helpers.StopDiscord();
        ImGui.EndDisabled();

        var bridgeStatus = !discord.Enabled ? "接入已关闭"
            : discord.BotId == 0 ? "等待机器人桥接上报"
            : DateTimeOffset.UtcNow - discord.LastSeen <= TimeSpan.FromSeconds(45)
                ? $"已收到桥接心跳，Bot ID {discord.BotId}"
                : $"桥接心跳超时，最近 Bot ID {discord.BotId}";
        ImGui.TextWrapped(bridgeStatus);
        ImGui.TextWrapped(discord.Status);
        var partyRequest = discord.PartyRequest;
        var autoParty = discord.AutoParty;
        if (ImGui.Checkbox("锁定 FATE 后喊话组队", ref partyRequest))
            helpers.SetDiscordParty(partyRequest, autoParty);
        ImGui.SameLine();
        if (ImGui.Checkbox("任务期间自动组队", ref autoParty))
            helpers.SetDiscordParty(partyRequest, autoParty);
        var labelWidth = ImGui.CalcTextSize("Discord 用户 ID").X + ImGui.GetStyle().ItemInnerSpacing.X;
        var inputWidth = Math.Max(80, Math.Min(360, ImGui.GetContentRegionAvail().X - labelWidth));
        ImGui.SetNextItemWidth(inputWidth);
        ImGui.InputText("Discord 用户 ID", ref discordOwner, 24, ImGuiInputTextFlags.CharsDecimal);
        ImGui.SetNextItemWidth(inputWidth);
        ImGui.InputText("Bot Token", ref discordToken, 256, ImGuiInputTextFlags.Password);
        var useSaved = discord.CredentialsSaved && discordOwner.Length == 0 && discordToken.Length == 0;
        ImGui.BeginDisabled(!useSaved && (string.IsNullOrWhiteSpace(discordOwner) || string.IsNullOrWhiteSpace(discordToken)));
        if (ImGui.Button("连接 Discord Bot"))
        {
            helpers.StartDiscordBridge(discordOwner, discordToken);
            discordOwner = discordToken = "";
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!discord.CredentialsSaved);
        if (ImGui.Button("清除已保存凭据"))
        {
            helpers.ClearDiscordCredentials();
            discordOwner = discordToken = "";
        }
        ImGui.EndDisabled();
        if (discord.CredentialsSaved) ImGui.TextWrapped("已加密保存用户 ID 和 Token，两框留空即可连接。");
        if (!string.IsNullOrEmpty(discord.BridgeStatus)) ImGui.TextWrapped(discord.BridgeStatus);
        ImGui.TextWrapped("填你自己的 Discord 用户 ID 和开发者后台 Bot 页面的 Token。看到 Bot ID 后，私聊机器人发送「状态」。");
    }

}
