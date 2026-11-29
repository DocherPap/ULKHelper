using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Info;

namespace ULKHelper.Automation;

// EndRequest is used to wait for all server pages, not a guessed delay or partial list.
internal sealed unsafe class IslandRosterGameSource(IGameInteropProvider interop, IDataManager data) : IIslandRosterSource, IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void EndRequestDelegate(InfoProxyInterface* self);
    private Hook<EndRequestDelegate>? hook;
    private int completed, requestBaseline, consumed;
    private bool inFlight;
    private DateTimeOffset requestAt;
    public string Diagnostics { get; private set; } = "尚未刷新玩家名单。";
    public string NativeDiagnostics()
    {
        var proxy = InfoProxyContentMember.Instance();
        return proxy == null ? "ContentMember 代理不可用。"
            : $"ContentMember 原生条数={proxy->EntryCount} 容量={proxy->DataSize} 请求编号={proxy->CurrentRequestId}/{proxy->NextRequestId} 显示标志={proxy->DisplayFlags}。";
    }
    private void EndRequest(InfoProxyInterface* self)
    {
        hook!.Original(self);
        try
        {
            if (self == (InfoProxyInterface*)InfoProxyContentMember.Instance()) Interlocked.Increment(ref completed);
        }
        catch { } // Never let optional bookkeeping throw across a native callback.
    }
    public bool Request()
    {
        if (inFlight && Volatile.Read(ref completed) == requestBaseline && DateTimeOffset.UtcNow - requestAt < TimeSpan.FromSeconds(30)) return false;
        var proxy = InfoProxyContentMember.Instance();
        if (proxy == null) return false;
        if (hook == null)
        {
            hook = interop.HookFromAddress<EndRequestDelegate>((nint)(*(nint**)proxy)[10], EndRequest);
            try { hook.Enable(); }
            catch { hook.Dispose(); hook = null; throw; }
        }
        requestBaseline = Volatile.Read(ref completed);
        var nextRequest = proxy->NextRequestId;
        var accepted = proxy->RequestData();
        inFlight = accepted || proxy->NextRequestId != nextRequest;
        requestAt = DateTimeOffset.UtcNow;
        return inFlight;
    }
    public IReadOnlyList<IslandMember>? TakeCompleted(uint territory)
    {
        var revision = Volatile.Read(ref completed);
        if (revision == consumed) return null;
        consumed = revision;
        inFlight = false;
        var proxy = InfoProxyContentMember.Instance();
        return ReadMembers(proxy, $"玩家名单回调 #{revision}");
    }

    private IReadOnlyList<IslandMember>? ReadMembers(InfoProxyContentMember* proxy, string source)
    {
        if (proxy == null || proxy->EntryCount > 200 || proxy->DataSize < proxy->EntryCount
            || proxy->EntryCount != 0 && proxy->CharData == null)
        {
            Diagnostics = $"{source}原生数据不可用（条目数 {(proxy == null ? 0 : proxy->EntryCount)}）。";
            return null;
        }
        if (proxy->EntryCount == 0) { Diagnostics = $"{source}：原生名单为空。"; return []; }
        var result = new List<IslandMember>();
        var characters = proxy->CharDataSpan;
        var members = proxy->MemberData;
        var missingName = 0;
        var missingWorld = 0;
        var worlds = data.GetExcelSheet<Lumina.Excel.Sheets.World>()!;
        for (var i = 0; i < proxy->EntryCount; i++)
        {
            var person = characters[i];
            var member = members[i];
            var name = person.NameString;
            if (string.IsNullOrWhiteSpace(name)) { missingName++; continue; }
            if (person.HomeWorld == 0) { missingWorld++; continue; }
            var world = worlds.TryGetRow(person.HomeWorld, out var row) ? row.Name.ExtractText() : person.HomeWorld.ToString();
            result.Add(new(new(name, person.HomeWorld), world, member.EntityId));
        }
        Diagnostics = $"{source}：原生 {proxy->EntryCount}，有效 {result.Count}，空名 {missingName}，无原始服务器 {missingWorld}。";
        return result;
    }
    public void Reset()
    {
        consumed = Volatile.Read(ref completed);
        Diagnostics = "尚未刷新当前副本的玩家名单。";
    }
    public void Dispose() { hook?.Dispose(); hook = null; }
}
