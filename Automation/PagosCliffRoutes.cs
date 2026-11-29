using System.Numerics;

namespace ULKHelper.Automation;

internal readonly record struct CliffStep(Vector3 Approach, Vector3 Direction);

internal sealed record PagosCliffLeg(Vector3 Takeoff, float Heading)
{
    public CliffStep Step => new(Takeoff, new Vector3(MathF.Sin(Heading), 0, MathF.Cos(Heading)));
}

internal sealed record PagosPlatform(string Id, string Name, uint UpperCrystal, ushort[] Fates,
    CliffRegion Area, PagosCliffLeg Entry, PagosCliffLeg Return)
{
    public bool Contains(Vector3 point) => IslandCliffRoutes.Contains(Area, point);
}

internal static class PagosCliffRoutes
{
    public const uint Territory = 763, Map = 467;
    private const uint LeftCrystal = 2472, RightCrystal = 2473;

    // Positions and facing: selected-four.json and CLIFF_POINT_RECORDS_20261128.md.
    // The region bounds are local navmesh candidates. Only complete paths may connect the legs.
    // The recorded displacement ends at the cliff step; the game determines the landing.
    public static readonly IReadOnlyList<PagosPlatform> Platforms = new PagosPlatform?[]
    {
        Platform("A", "娄希", RightCrystal, [1364], "763-694",
            new(new(537.940185546875f, -585.7415771484375f, -70.575439453125f), .7016873359680176f),
            new(new(510.0562744140625f, -629.876953125f, -55.47989273071289f), -.542015552520752f)),
        Platform("B", "大眼／荷鲁斯", RightCrystal, [1363, 1359], "763-2283",
            new(new(424.4559326171875f, -591.0686645507812f, -45.23519515991211f), -1.2983899116516113f),
            new(new(410.8353271484375f, -627.5020751953125f, -36.189903259277344f), .37503790855407715f)),
        Platform("C", "倒光", LeftCrystal, [], "763-1999",
            new(new(-621.7960205078125f, -620.468994140625f, -2.375f), -.38505125045776367f),
            new(new(-723.7333374023438f, -646.7857055664062f, 58.5589599609375f), -.41868308186531067f)),
        Platform("D", "双牛", LeftCrystal, [1358], "763-1279",
            new(new(-577.39501953125f, -621.7789916992188f, -10.029000282287598f), .17643332481384277f),
            new(new(-574.0933227539062f, -658.2814331054688f, 4.181868076324463f), -.353609561920166f)),
    }.OfType<PagosPlatform>().ToArray();

    private static PagosPlatform? Platform(string id, string name, uint crystal, ushort[] fates, string area,
        PagosCliffLeg entry, PagosCliffLeg exit) =>
        IslandCliffRoutes.All.FirstOrDefault(region => region.Id == area && region.Territory == Territory) is { } region
            ? new(id, name, crystal, fates, region, entry, exit) : null;

    public static PagosPlatform? ForFate(ushort? fate) =>
        fate is { } id ? Platforms.FirstOrDefault(platform => platform.Fates.Contains(id)) : null;

    public static PagosPlatform? At(Vector3 point) =>
        Platforms.FirstOrDefault(platform => platform.Contains(point));
}

internal sealed class PagosWalkMode(Func<bool?> read, Action<bool> write)
{
    private readonly HashSet<object> owners = [];
    private bool? previous;

    // World X/Z from the nine 2026-11-28 recorded ice dragon positions.
    private static readonly Vector2[] Dragons =
    [
        new(-710.7075f, 49.39039f), new(-324.178f, 19.02795f), new(311.0121f, 190.6105f),
        new(401.579f, -37.52631f), new(520.8664f, -58.06501f), new(-139.4827f, -187.8234f),
        new(-251.8807f, -126.6042f), new(-361.9697f, -336.6769f), new(-275.89838f, -205.37122f),
    ];

    public static bool NearDragon(Vector3 point) =>
        Dragons.Any(centre => Vector2.DistanceSquared(new(point.X, point.Z), centre) <= 20 * 20);

    public bool Set(object owner, bool required)
    {
        if (required) owners.Add(owner);
        else owners.Remove(owner);
        if (owners.Count == 0 && previous == null) return true;
        var current = read();
        if (current == null) return false;
        if (owners.Count > 0)
        {
            previous ??= current;
            if (current == false) write(true);
            return read() == true;
        }
        if (previous is { } restore)
        {
            if (current != restore) write(restore);
            previous = null;
        }
        return true;
    }

    public void Reset()
    {
        owners.Clear();
        previous = null;
    }
}
