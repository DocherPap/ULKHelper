namespace ULKHelper.Automation;

internal sealed class BunnyFateEnmity
{
    private readonly Dictionary<ulong, uint> living = new();
    private DateTimeOffset? confirmedSince;

    public int LivingCount => living.Count;
    public int ConfirmedCount { get; private set; }

    public void Observe(ulong objectId, uint entityId)
    {
        if (living.TryAdd(objectId, entityId)) confirmedSince = null;
        else living[objectId] = entityId;
    }

    public void Defeated(ulong objectId) => living.Remove(objectId);

    public bool Ready(IReadOnlySet<uint>? enmity, DateTimeOffset now)
    {
        ConfirmedCount = enmity == null ? 0 : living.Values.Count(enmity.Contains);
        if (living.Count == 0 || ConfirmedCount != living.Count)
        {
            confirmedSince = null;
            return false;
        }
        confirmedSince ??= now;
        return now - confirmedSince.Value >= TimeSpan.FromSeconds(1);
    }

    public void Reset()
    {
        living.Clear();
        confirmedSince = null;
        ConfirmedCount = 0;
    }
}
