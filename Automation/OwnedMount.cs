namespace ULKHelper.Automation;

internal sealed record OwnedMount(uint Id, string Name, bool Immobile = false)
{
    // CN local Mount sheet, 2026-11-26: row 1 = 专属陆行鸟, IsImmobile=false.
    public static uint Default(IReadOnlyList<OwnedMount> owned) =>
        owned.FirstOrDefault(m => m.Id == 1 && !m.Immobile)?.Id
        ?? owned.FirstOrDefault(m => !m.Immobile)?.Id ?? 0;
}
