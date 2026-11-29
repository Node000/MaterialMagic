using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Random = System.Random;
using Template = SecondFloorPatternLibrary.Template;
using Variant = SecondFloorPatternLibrary.Variant;

internal static partial class SecondFloorPatternGenerator
{
    private const int TrianglePortsPerRegion = 80;
    private const int TrianglePortsPerSearch = 32;
    private const int TriangleOptionProbesPerPort = 96;
    private const int TriangleOptionsPerPort = 4;
    private const int TriangleBridgePlacements = 40;
    private const int TriangleBOffsetsPerBridge = 3;
    private const int TriangleABLayouts = 60;
    private const int TriangleCPairsPerKey = 10;
    private const int TriangleClosingProbes = 24000;

    private readonly struct TrianglePort
    {
        public readonly int StripIndex;
        public readonly Vector2Int Cell;
        public readonly Vector2Int Direction;
        public Vector2Int Outside => Cell + Direction;

        public TrianglePort(int stripIndex, Vector2Int cell, Vector2Int direction)
        {
            StripIndex = stripIndex;
            Cell = cell;
            Direction = direction;
        }

        public TrianglePort Move(Vector2Int offset) => new TrianglePort(StripIndex, Cell + offset, Direction);
    }

    private sealed class TriangleRegion
    {
        public readonly HashSet<Vector2Int> Occupied = new HashSet<Vector2Int>();
        public readonly HashSet<Vector2Int> Halo;
        public readonly List<TrianglePort> Ports = new List<TrianglePort>();

        public TriangleRegion(Region region, Random random, int maxPorts = TrianglePortsPerRegion)
        {
            foreach (var strip in region.Strips)
                Occupied.UnionWith(strip.Positions);
            Halo = TriangleHalo(Occupied);

            foreach (var strip in region.Strips)
            {
                if (strip.Template.NoLoop)
                    continue;
                bool hasPortals = false;
                foreach (var cell in strip.Variant.Cells)
                    hasPortals |= cell.IsPortal;
                foreach (var cell in strip.Variant.Cells)
                {
                    if (hasPortals && !cell.IsPortal)
                        continue;
                    var position = strip.Origin + cell.Position;
                    foreach (var direction in Directions)
                        if (!Occupied.Contains(position + direction))
                            Ports.Add(new TrianglePort(strip.Index, position, direction));
                }
            }

            TriangleShuffle(Ports, random);
            if (Ports.Count > maxPorts)
                Ports.RemoveRange(maxPorts, Ports.Count - maxPorts);
        }
    }

    private sealed class TriangleBridgeOption
    {
        public readonly Template Template;
        public readonly Variant Variant;
        public readonly Vector2Int Anchor;
        public readonly List<TrianglePort> Exits;

        public readonly IReadOnlyList<Template> Versions;

        public TriangleBridgeOption(Template template, Variant variant, Vector2Int anchor, List<TrianglePort> exits, IReadOnlyList<Template> versions = null)
        {
            Template = template;
            Variant = variant;
            Versions = versions ?? template.FamilyVersions;
            Anchor = anchor;
            Exits = exits;
        }
    }

    private sealed class TriangleBridge
    {
        public readonly TriangleBridgeOption Option;
        public readonly TrianglePort Host;
        public readonly Vector2Int Origin;
        public readonly HashSet<Vector2Int> Occupied;
        public readonly HashSet<Vector2Int> Halo;
        public readonly List<TrianglePort> Exits;

        public TriangleBridge(TriangleBridgeOption option, TrianglePort host, Vector2Int origin,
            List<TrianglePort> exits)
        {
            Option = option;
            Host = host;
            Origin = origin;
            Exits = exits;
            Occupied = new HashSet<Vector2Int>();
            foreach (var cell in option.Variant.Cells)
                Occupied.Add(origin + cell.Position);
            Halo = TriangleHalo(Occupied);
        }
    }

    private readonly struct TriangleLanding
    {
        public readonly TriangleBridge Bridge;
        public readonly TrianglePort Exit;
        public readonly TrianglePort Target;

        public TriangleLanding(TriangleBridge bridge, TrianglePort exit, TrianglePort target)
        {
            Bridge = bridge;
            Exit = exit;
            Target = target;
        }
    }

    private static bool TryAssemble(Region[] regions, IReadOnlyList<Template> templates,
        Dictionary<string, int> counts, Random random, Random versionRandom, out List<Strip> strips, out List<Join> joins)
    {
        strips = null;
        joins = null;
        var a = new TriangleRegion(regions[0], random);
        var b = new TriangleRegion(regions[1], random);
        var c = new TriangleRegion(regions[2], random);
        if (a.Ports.Count == 0 || b.Ports.Count == 0 || c.Ports.Count < 2)
            return false;

        var options = TriangleBridgeOptions(templates, counts);
        // Existing libraries used an unweighted shuffle of bridge placements. Keep their seeded results.
        bool weightedFamilies = false;
        foreach (var root in templates)
            weightedFamilies |= root.FamilyVersions.Count > 1;
        if (!weightedFamilies)
            TriangleShuffle(options, random);
        var optionsAB = TriangleOptionsForPair(options, regions[0].Settings, regions[1].Settings);
        var optionsBC = TriangleOptionsForPair(options, regions[1].Settings, regions[2].Settings);
        var optionsCA = TriangleOptionsForPair(options, regions[2].Settings, regions[0].Settings);
        if (optionsAB.Count == 0 || optionsBC.Count == 0 || optionsCA.Count == 0)
            return false;

        // Leave A fixed. Translate B onto the first bridge, then use the remaining two bridges to locate C.
        // The local template variants are never rotated as part of moving a region.
        var cPairs = TrianglePortPairs(c.Ports);
        var candidatesAB = TriangleBridgeCandidates(a, Vector2Int.zero, optionsAB, null, Vector2Int.zero, null, random, weightedFamilies);
        int layouts = 0;
        foreach (var ab in candidatesAB)
        {
            int offsetsForBridge = 0;
            var checkedOffsets = new HashSet<Vector2Int>();
            foreach (var exitAB in ab.Exits)
            {
                foreach (var portB in b.Ports)
                {
                    if (portB.Direction != -exitAB.Direction)
                        continue;
                    var bOffset = exitAB.Outside - portB.Cell;
                    if (!checkedOffsets.Add(bOffset) ||
                        !TriangleRegionFits(b, bOffset, a.Halo, null, Vector2Int.zero, ab.Occupied))
                        continue;
                    if (++layouts > TriangleABLayouts)
                        return false;

                    if (TryCloseTriangle(a, b, c, bOffset, ab, optionsBC, optionsCA, cPairs, counts, random, weightedFamilies,
                        out var bc, out var ca, out var cOffset))
                    {
                        strips = new List<Strip>();
                        joins = new List<Join>();
                        TriangleAppendRegion(regions[0], Vector2Int.zero, strips, joins);
                        TriangleAppendRegion(regions[1], bOffset, strips, joins);
                        TriangleAppendRegion(regions[2], cOffset, strips, joins);
                        TriangleAppendBridge(new TriangleLanding(ab, exitAB, portB.Move(bOffset)), strips, joins, versionRandom);
                        TriangleAppendBridge(bc, strips, joins, versionRandom);
                        TriangleAppendBridge(ca, strips, joins, versionRandom);
                        return true;
                    }

                    if (++offsetsForBridge >= TriangleBOffsetsPerBridge)
                        break;
                }
                if (offsetsForBridge >= TriangleBOffsetsPerBridge)
                    break;
            }
        }
        return false;
    }

    private static bool TryCloseTriangle(TriangleRegion a, TriangleRegion b, TriangleRegion c, Vector2Int bOffset,
        TriangleBridge ab, List<TriangleBridgeOption> optionsBC, List<TriangleBridgeOption> optionsCA,
        Dictionary<(Vector2Int, Vector2Int, Vector2Int), List<(TrianglePort, TrianglePort)>> cPairs,
        Dictionary<string, int> counts, Random random, bool weightedFamilies, out TriangleLanding landingBC, out TriangleLanding landingCA,
        out Vector2Int cOffset)
    {
        landingBC = landingCA = default;
        cOffset = default;

        var candidatesCA = TriangleBridgeCandidates(a, Vector2Int.zero, optionsCA, b.Halo, bOffset, ab.Halo, random, weightedFamilies);
        var candidatesBC = TriangleBridgeCandidates(b, bOffset, optionsBC, a.Halo, Vector2Int.zero, ab.Halo, random, weightedFamilies);
        int probes = 0;
        foreach (var ca in candidatesCA)
        {
            foreach (var bc in candidatesBC)
            {
                if (!TriangleBridgeCapacity(ab.Option.Template, bc.Option.Template, ca.Option.Template, counts) ||
                    ca.Halo.Overlaps(bc.Occupied))
                    continue;

                foreach (var exitCA in ca.Exits)
                {
                    if (bc.Occupied.Contains(exitCA.Outside))
                        continue;
                    foreach (var exitBC in bc.Exits)
                    {
                        if (++probes > TriangleClosingProbes)
                            return false;
                        if (ca.Occupied.Contains(exitBC.Outside))
                            continue;
                        var key = (exitBC.Outside - exitCA.Outside, -exitCA.Direction, -exitBC.Direction);
                        if (!cPairs.TryGetValue(key, out var pairs))
                            continue;

                        // The matching displacement and facing directions fix C's translation and both doors.
                        foreach (var pair in pairs)
                        {
                            var offset = exitCA.Outside - pair.Item1.Cell;
                            if (!TriangleRegionFits(c, offset, a.Halo, b.Halo, bOffset, ab.Halo, bc.Occupied, ca.Occupied))
                                continue;
                            landingBC = new TriangleLanding(bc, exitBC, pair.Item2.Move(offset));
                            landingCA = new TriangleLanding(ca, exitCA, pair.Item1.Move(offset));
                            cOffset = offset;
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    private static List<TriangleBridgeOption> TriangleBridgeOptions(IReadOnlyList<Template> templates,
        Dictionary<string, int> counts)
    {
        var options = new List<TriangleBridgeOption>();
        foreach (var template in templates)
        {
            if (template.Role != "bridge" || !TriangleHasCapacity(template, 1, counts))
                continue;
            foreach (var variant in template.Variants)
            {
                var occupied = new HashSet<Vector2Int>();
                var portals = new List<Vector2Int>();
                var degree = new Dictionary<Vector2Int, int>();
                foreach (var cell in variant.Cells)
                {
                    occupied.Add(cell.Position);
                    degree.Add(cell.Position, 0);
                    if (cell.IsPortal)
                        portals.Add(cell.Position);
                }
                if (portals.Count == 0)
                {
                    foreach (var edge in variant.Edges)
                    {
                        ++degree[edge.A];
                        ++degree[edge.B];
                    }
                    foreach (var cell in variant.Cells)
                        if (degree[cell.Position] == 1)
                            portals.Add(cell.Position);
                }
                // If a bridge marks any portals they are mandatory; do not add an unmarked fallback.
                if (portals.Count < 2)
                    continue;

                foreach (var anchor in portals)
                {
                    var exits = new List<TrianglePort>();
                    foreach (var exit in portals)
                    {
                        if (exit == anchor)
                            continue;
                        foreach (var direction in Directions)
                            if (!occupied.Contains(exit + direction))
                                exits.Add(new TrianglePort(-1, exit, direction));
                    }
                    if (exits.Count != 0)
                        options.Add(new TriangleBridgeOption(template, variant, anchor, exits));
                }
            }
        }
        return options;
    }

    private static List<TriangleBridgeOption> TriangleOptionsForPair(List<TriangleBridgeOption> options,
        SlotSettings first, SlotSettings second)
    {
        var matching = new List<TriangleBridgeOption>();
        foreach (var option in options)
        {
            var versions = option.Versions.Where(t => first.Allows(t) && second.Allows(t)).ToArray();
            if (versions.Length == option.Versions.Count) matching.Add(option);
            else if (versions.Length != 0) matching.Add(new TriangleBridgeOption(option.Template, option.Variant, option.Anchor, option.Exits, versions));
        }
        return matching;
    }

    private static List<TriangleBridge> TriangleBridgeCandidates(TriangleRegion host, Vector2Int hostOffset,
        List<TriangleBridgeOption> options, HashSet<Vector2Int> thirdRegionHalo, Vector2Int thirdRegionOffset,
        HashSet<Vector2Int> otherBridgeHalo, Random random, bool weightedFamilies)
    {
        var result = new List<TriangleBridge>();
        var optionOrder = new List<TriangleBridgeOption>(options);
        var byRoot = new Dictionary<Template, List<TriangleBridgeOption>>();
        var roots = new List<Template>();
        if (weightedFamilies)
            foreach (var option in options)
            {
                if (!byRoot.TryGetValue(option.Template, out var familyOptions))
                {
                    byRoot.Add(option.Template, familyOptions = new List<TriangleBridgeOption>());
                    roots.Add(option.Template);
                }
                familyOptions.Add(option);
            }
        for (int p = 0; p < host.Ports.Count && p < TrianglePortsPerSearch; p++)
        {
            var port = host.Ports[p].Move(hostOffset);
            if (TriangleBridgeBlocked(port.Outside, host, hostOffset, thirdRegionHalo, thirdRegionOffset, otherBridgeHalo))
                continue;

            if (weightedFamilies)
            {
                optionOrder.Clear();
                var rootOrder = new List<Template>(WeightedOrder(roots, random));
                foreach (var root in rootOrder)
                    TriangleShuffle(byRoot[root], random);
                // Give every family its weighted turn before considering extra rotations/anchors of any family.
                for (int rotationOrAnchor = 0; optionOrder.Count < options.Count; rotationOrAnchor++)
                    foreach (var root in rootOrder)
                        if (rotationOrAnchor < byRoot[root].Count)
                            optionOrder.Add(byRoot[root][rotationOrAnchor]);
            }
            else TriangleShuffle(optionOrder, random);
            int placedForPort = 0;
            for (int i = 0; i < optionOrder.Count && i < TriangleOptionProbesPerPort; i++)
            {
                var option = optionOrder[i];
                var origin = port.Outside - option.Anchor;
                bool fits = true;
                foreach (var cell in option.Variant.Cells)
                {
                    if (!TriangleBridgeBlocked(origin + cell.Position, host, hostOffset,
                        thirdRegionHalo, thirdRegionOffset, otherBridgeHalo))
                        continue;
                    fits = false;
                    break;
                }
                if (!fits)
                    continue;

                var exits = new List<TrianglePort>();
                foreach (var exit in option.Exits)
                {
                    var worldExit = exit.Move(origin);
                    if (!host.Halo.Contains(worldExit.Outside - hostOffset) &&
                        !TriangleBridgeBlocked(worldExit.Outside, host, hostOffset,
                            thirdRegionHalo, thirdRegionOffset, otherBridgeHalo))
                        exits.Add(worldExit);
                }
                if (exits.Count == 0)
                    continue;

                TriangleShuffle(exits, random);
                result.Add(new TriangleBridge(option, port, origin, exits));
                if (result.Count >= TriangleBridgePlacements)
                    return result;
                if (++placedForPort >= TriangleOptionsPerPort)
                    break;
            }
        }
        return result;
    }

    private static bool TriangleBridgeBlocked(Vector2Int position, TriangleRegion host, Vector2Int hostOffset,
        HashSet<Vector2Int> thirdRegionHalo, Vector2Int thirdRegionOffset, HashSet<Vector2Int> otherBridgeHalo) =>
        host.Occupied.Contains(position - hostOffset) ||
        (thirdRegionHalo != null && thirdRegionHalo.Contains(position - thirdRegionOffset)) ||
        (otherBridgeHalo != null && otherBridgeHalo.Contains(position));

    private static Dictionary<(Vector2Int, Vector2Int, Vector2Int), List<(TrianglePort, TrianglePort)>>
        TrianglePortPairs(List<TrianglePort> ports)
    {
        var pairs = new Dictionary<(Vector2Int, Vector2Int, Vector2Int), List<(TrianglePort, TrianglePort)>>();
        for (int i = 0; i < ports.Count; i++)
        {
            for (int j = 0; j < ports.Count; j++)
            {
                if (i == j)
                    continue;
                var a = ports[i];
                var b = ports[j];
                var key = (b.Cell - a.Cell, a.Direction, b.Direction);
                if (!pairs.TryGetValue(key, out var list))
                {
                    list = new List<(TrianglePort, TrianglePort)>();
                    pairs.Add(key, list);
                }
                if (list.Count < TriangleCPairsPerKey)
                    list.Add((a, b));
            }
        }
        return pairs;
    }

    // Padded sets forbid both overlap and wall contact. Plain occupied sets allow wall contact with
    // an endpoint region, but its two bridge doors are added explicitly rather than inferred from adjacency.
    private static bool TriangleRegionFits(TriangleRegion region, Vector2Int offset, HashSet<Vector2Int> aHalo,
        HashSet<Vector2Int> bHalo, Vector2Int bOffset, HashSet<Vector2Int> blocked,
        HashSet<Vector2Int> bridgeBC = null, HashSet<Vector2Int> bridgeCA = null)
    {
        foreach (var cell in region.Occupied)
        {
            var position = cell + offset;
            if (aHalo.Contains(position) || blocked.Contains(position) ||
                (bHalo != null && bHalo.Contains(position - bOffset)) ||
                (bridgeBC != null && bridgeBC.Contains(position)) ||
                (bridgeCA != null && bridgeCA.Contains(position)))
                return false;
        }
        return true;
    }

    private static HashSet<Vector2Int> TriangleHalo(HashSet<Vector2Int> cells)
    {
        var halo = new HashSet<Vector2Int>(cells);
        foreach (var cell in cells)
            foreach (var direction in Directions)
                halo.Add(cell + direction);
        return halo;
    }

    private static bool TriangleHasCapacity(Template template, int requested, Dictionary<string, int> counts)
    {
        return requested <= (long)Capacity(template) - Used(counts, template);
    }

    private static bool TriangleBridgeCapacity(Template ab, Template bc, Template ca, Dictionary<string, int> counts)
    {
        string familyAB = ab.FamilyId, familyBC = bc.FamilyId, familyCA = ca.FamilyId;
        int abUses = 1 + (familyAB == familyBC ? 1 : 0) + (familyAB == familyCA ? 1 : 0);
        // A distinct CA family's single-use capacity was already checked when collecting options.
        return TriangleHasCapacity(ab, abUses, counts) &&
            (familyBC == familyAB || TriangleHasCapacity(bc, familyBC == familyCA ? 2 : 1, counts));
    }

    private static void TriangleAppendRegion(Region region, Vector2Int offset, List<Strip> strips, List<Join> joins)
    {
        foreach (var strip in region.Strips)
            strips.Add(strip.Move(offset));
        foreach (var join in region.Joins)
            joins.Add(join.Move(offset));
    }

    private static void TriangleAppendBridge(TriangleLanding landing, List<Strip> strips, List<Join> joins, Random versionRandom)
    {
        var bridge = landing.Bridge;
        var template = SelectVersion(bridge.Option.Versions, versionRandom);
        var variant = bridge.Option.Variant;
        if (template != bridge.Option.Template)
            foreach (var placement in PlacementVariants(template))
                if (placement.QuarterTurns == variant.QuarterTurns)
                {
                    variant = placement;
                    break;
                }
        int index = strips.Count;
        strips.Add(new Strip(index, -1, template, variant, bridge.Origin));
        joins.Add(new Join(bridge.Host.StripIndex, index, bridge.Host.Cell, bridge.Host.Outside));
        joins.Add(new Join(index, landing.Target.StripIndex, landing.Exit.Cell, landing.Target.Cell));
    }

    private static void TriangleShuffle<T>(List<T> items, Random random)
    {
        for (int i = items.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            T value = items[i];
            items[i] = items[j];
            items[j] = value;
        }
    }

    private const int GraphPortsPerRegion = 96;
    private const int K32ChainRetries = 12;

    /// <summary>General region-graph assembler supporting 1-region, 3-region triangle, 5-region K3,2, and custom bridged topologies.</summary>
    private static bool TryAssembleGraph(Region[] regions, IReadOnlyList<(int From, int To)> regionLinks, Template[] bridges,
        Dictionary<string, int> counts, Random random, Random versionRandom, out List<Strip> strips, out List<Join> joins)
    {
        int n = regions.Length;
        if (n == 1)
        {
            strips = new List<Strip>(regions[0].Strips);
            joins = new List<Join>(regions[0].Joins);
            return true;
        }
        if (n == 3 && regionLinks.Count == 3)
        {
            return TryAssemble(regions, bridges, counts, random, versionRandom, out strips, out joins);
        }

        strips = null;
        joins = null;

        var localRegions = new TriangleRegion[n];
        for (int i = 0; i < n; i++) localRegions[i] = new TriangleRegion(regions[i], random, GraphPortsPerRegion);

        var adj = new HashSet<int>[n];
        for (int i = 0; i < n; i++) adj[i] = new HashSet<int>();
        foreach (var (u, v) in regionLinks)
        {
            adj[u].Add(v);
            adj[v].Add(u);
        }

        // Detect K3,2 (5 regions, 6 edges: 2 cores of degree 3 + 3 leaves of degree 2 all connected to both cores)
        if (TryDetectK32(n, regionLinks, adj, out int core0, out int core1, out var leaves))
        {
            return TryAssembleK32(regions, localRegions, core0, core1, leaves, bridges, counts, random, versionRandom, out strips, out joins);
        }

        var seq = new List<int> { 0 };
        var used = new HashSet<int> { 0 };
        while (seq.Count < n)
        {
            int best = -1, bestDeg = -1;
            for (int i = 0; i < n; i++)
            {
                if (used.Contains(i)) continue;
                int d = 0;
                foreach (int nbr in adj[i]) if (used.Contains(nbr)) d++;
                if (d > bestDeg) { bestDeg = d; best = i; }
            }
            seq.Add(best);
            used.Add(best);
        }
        int[] order = seq.ToArray();

        var offsets = new Vector2Int?[n];
        var placedBridges = new List<TriangleLanding>();
        var usedCounts = new Dictionary<string, int>(counts);

        offsets[order[0]] = Vector2Int.zero;

        HashSet<Vector2Int> BuildOccAll()
        {
            var occ = new HashSet<Vector2Int>();
            for (int i = 0; i < n; i++)
                if (offsets[i].HasValue)
                    foreach (var p in localRegions[i].Occupied) occ.Add(p + offsets[i].Value);
            foreach (var br in placedBridges)
                foreach (var p in br.Bridge.Occupied) occ.Add(p);
            return occ;
        }

        HashSet<Vector2Int> BuildHalo(int skipRegion = -1)
        {
            var halo = new HashSet<Vector2Int>();
            for (int i = 0; i < n; i++)
                if (i != skipRegion && offsets[i].HasValue)
                    foreach (var p in localRegions[i].Halo) halo.Add(p + offsets[i].Value);
            foreach (var br in placedBridges)
                foreach (var p in br.Bridge.Halo) halo.Add(p);
            return halo;
        }

        for (int step = 1; step < n; step++)
        {
            int cur = order[step];
            var placedNeighbors = new List<int>();
            foreach (int nbr in adj[cur])
                if (offsets[nbr].HasValue) placedNeighbors.Add(nbr);

            var occAll = BuildOccAll();
            var haloAll = BuildHalo();

            if (placedNeighbors.Count == 0)
            {
                int maxX = int.MinValue;
                foreach (var p in occAll) if (p.x > maxX) maxX = p.x;
                offsets[cur] = new Vector2Int(maxX + 6, 0);
                continue;
            }

            if (placedNeighbors.Count == 1)
            {
                int u = placedNeighbors[0];
                var allOpts = TriangleBridgeOptions(bridges, usedCounts);
                var opts = TriangleOptionsForPair(allOpts, regions[u].Settings, regions[cur].Settings);
                if (opts.Count == 0) return false;
                var haloExceptU = BuildHalo(u);
                var bList = TriangleBridgeCandidates(localRegions[u], offsets[u].Value, opts, haloExceptU, Vector2Int.zero, null, random, true);
                bool placed = false;
                foreach (var br in bList)
                {
                    foreach (var exit in br.Exits)
                    {
                        var needDir = -exit.Direction;
                        foreach (var port in localRegions[cur].Ports)
                        {
                            if (port.Direction != needDir) continue;
                            var offset = exit.Outside - port.Cell;
                            bool fits = true;
                            foreach (var c in localRegions[cur].Occupied)
                            {
                                var wp = c + offset;
                                if (occAll.Contains(wp) || haloAll.Contains(wp) || br.Occupied.Contains(wp)) { fits = false; break; }
                            }
                            if (!fits) continue;
                            offsets[cur] = offset;
                            placedBridges.Add(new TriangleLanding(br, exit, port.Move(offset)));
                            RecordUse(usedCounts, br.Option.Template);
                            placed = true;
                            break;
                        }
                        if (placed) break;
                    }
                    if (placed) break;
                }
                if (!placed) return false;
            }
            else
            {
                int u = placedNeighbors[0];
                int v = placedNeighbors[1];
                var allOpts = TriangleBridgeOptions(bridges, usedCounts);
                var optsU = TriangleOptionsForPair(allOpts, regions[u].Settings, regions[cur].Settings);
                var optsV = TriangleOptionsForPair(allOpts, regions[v].Settings, regions[cur].Settings);
                if (optsU.Count == 0 || optsV.Count == 0) return false;
                var haloExceptU = BuildHalo(u);
                var haloExceptV = BuildHalo(v);
                var candU = TriangleBridgeCandidates(localRegions[u], offsets[u].Value, optsU, haloExceptU, Vector2Int.zero, null, random, true);
                var candV = TriangleBridgeCandidates(localRegions[v], offsets[v].Value, optsV, haloExceptV, Vector2Int.zero, null, random, true);
                var pairLookup = TrianglePortPairs(localRegions[cur].Ports);
                bool closed = false;
                int probes = 0;

                foreach (var bU in candU)
                {
                    foreach (var bV in candV)
                    {
                        if (!TriangleHasCapacity(bU.Option.Template,
                            bU.Option.Template.FamilyId == bV.Option.Template.FamilyId ? 2 : 1, usedCounts)) continue;
                        bool touch = false;
                        foreach (var p in bV.Occupied) if (bU.Halo.Contains(p)) { touch = true; break; }
                        if (touch) continue;

                        foreach (var exitU in bU.Exits)
                        {
                            if (occAll.Contains(exitU.Outside) || haloAll.Contains(exitU.Outside)) continue;
                            foreach (var exitV in bV.Exits)
                            {
                                if (++probes > TriangleClosingProbes) break;
                                if (occAll.Contains(exitV.Outside) || haloAll.Contains(exitV.Outside)) continue;
                                var key = (exitV.Outside - exitU.Outside, -exitU.Direction, -exitV.Direction);
                                if (!pairLookup.TryGetValue(key, out var matches)) continue;
                                foreach (var (portU, portV) in matches)
                                {
                                    var offset = exitU.Outside - portU.Cell;
                                    bool fits = true;
                                    foreach (var c in localRegions[cur].Occupied)
                                    {
                                        var wp = c + offset;
                                        if (occAll.Contains(wp) || haloAll.Contains(wp) ||
                                            bU.Occupied.Contains(wp) || bV.Occupied.Contains(wp)) { fits = false; break; }
                                    }
                                    if (!fits) continue;
                                    offsets[cur] = offset;
                                    placedBridges.Add(new TriangleLanding(bU, exitU, portU.Move(offset)));
                                    placedBridges.Add(new TriangleLanding(bV, exitV, portV.Move(offset)));
                                    RecordUse(usedCounts, bU.Option.Template);
                                    RecordUse(usedCounts, bV.Option.Template);
                                    closed = true;
                                    break;
                                }
                                if (closed) break;
                            }
                            if (closed || probes > TriangleClosingProbes) break;
                        }
                        if (closed || probes > TriangleClosingProbes) break;
                    }
                    if (closed || probes > TriangleClosingProbes) break;
                }
                if (!closed) return false;
            }
        }

        strips = new List<Strip>();
        joins = new List<Join>();
        for (int i = 0; i < n; i++)
            TriangleAppendRegion(regions[i], offsets[i].Value, strips, joins);
        foreach (var br in placedBridges)
            TriangleAppendBridge(br, strips, joins, versionRandom);
        return true;
    }

    private static bool TryDetectK32(int n, IReadOnlyList<(int From, int To)> regionLinks, HashSet<int>[] adj,
        out int core0, out int core1, out int[] leaves)
    {
        core0 = core1 = -1;
        leaves = null;
        if (n != 5 || regionLinks.Count != 6) return false;
        var coreList = new List<int>(2);
        var leafList = new List<int>(3);
        for (int i = 0; i < n; i++)
        {
            if (adj[i].Count == 3) coreList.Add(i);
            else if (adj[i].Count == 2) leafList.Add(i);
            else return false;
        }
        if (coreList.Count != 2 || leafList.Count != 3) return false;
        foreach (int leaf in leafList)
        {
            if (!adj[leaf].Contains(coreList[0]) || !adj[leaf].Contains(coreList[1]))
                return false;
        }
        core0 = coreList[0];
        core1 = coreList[1];
        leaves = leafList.ToArray();
        return true;
    }

    private static int RegionSpan(TriangleRegion region)
    {
        int minX = int.MaxValue, maxX = int.MinValue, minY = int.MaxValue, maxY = int.MinValue;
        foreach (var cell in region.Occupied)
        {
            if (cell.x < minX) minX = cell.x;
            if (cell.x > maxX) maxX = cell.x;
            if (cell.y < minY) minY = cell.y;
            if (cell.y > maxY) maxY = cell.y;
        }
        return (maxX - minX + 1) + (maxY - minY + 1);
    }

    private static Vector2 RegionCentroid(TriangleRegion region, Vector2Int offset)
    {
        if (region.Occupied.Count == 0) return offset;
        double sx = 0d, sy = 0d;
        foreach (var cell in region.Occupied)
        {
            sx += cell.x + offset.x;
            sy += cell.y + offset.y;
        }
        return new Vector2((float)(sx / region.Occupied.Count), (float)(sy / region.Occupied.Count));
    }

    private sealed class RotatedRegionVariant
    {
        public readonly int QuarterTurns;
        public readonly Region Region;
        public readonly TriangleRegion Local;
        public readonly Dictionary<(Vector2Int, Vector2Int, Vector2Int), List<(TrianglePort, TrianglePort)>> PairLookup;

        public RotatedRegionVariant(int quarterTurns, Region region, TriangleRegion local,
            Dictionary<(Vector2Int, Vector2Int, Vector2Int), List<(TrianglePort, TrianglePort)>> pairLookup)
        {
            QuarterTurns = quarterTurns;
            Region = region;
            Local = local;
            PairLookup = pairLookup;
        }
    }

    private static RotatedRegionVariant[] BuildRotatedVariants(Region baseRegion, Random random, bool includePairLookup)
    {
        var arr = new RotatedRegionVariant[4];
        for (int r = 0; r < 4; r++)
        {
            var rotReg = baseRegion.RotateQuarterTurns(r);
            var tri = new TriangleRegion(rotReg, random, GraphPortsPerRegion);
            var lookup = includePairLookup ? TrianglePortPairs(tri.Ports) : null;
            arr[r] = new RotatedRegionVariant(r, rotReg, tri, lookup);
        }
        return arr;
    }

    private static bool TryAssembleK32(Region[] regions, TriangleRegion[] localRegions, int core0, int core1, int[] leaves,
        Template[] bridges, Dictionary<string, int> counts, Random random, Random versionRandom,
        out List<Strip> strips, out List<Join> joins)
    {
        strips = null;
        joins = null;

        // Place the most compact leaf on the central axis first so core0 and core1 stay close enough
        // for the larger leaves to close cleanly on opposite sides.
        var baseLeaves = (int[])leaves.Clone();
        System.Array.Sort(baseLeaves, (a, b) => RegionSpan(localRegions[a]).CompareTo(RegionSpan(localRegions[b])));

        var rotatedVariants = new RotatedRegionVariant[regions.Length][];
        var leafSet = new HashSet<int>(baseLeaves);
        for (int i = 0; i < regions.Length; i++)
            rotatedVariants[i] = BuildRotatedVariants(regions[i], random, leafSet.Contains(i));

        var prefDirs = new Vector2Int?[] { Vector2Int.right, Vector2Int.up, null };

        for (int chainTry = 0; chainTry < K32ChainRetries; chainTry++)
        {
            int rotShift = chainTry < 6 ? 0 : (chainTry - 5) % 3;
            int leaf0 = baseLeaves[rotShift];
            int leaf1 = baseLeaves[(rotShift + 1) % 3];
            int leaf2 = baseLeaves[(rotShift + 2) % 3];
            var prefDir = prefDirs[chainTry % prefDirs.Length];

            var offsets = new Vector2Int?[regions.Length];
            var chosenRot = new int[regions.Length];
            var placedBridges = new List<TriangleLanding>(6);
            var usedCounts = new Dictionary<string, int>(counts);
            offsets[core0] = Vector2Int.zero;
            chosenRot[core0] = 0;

            TriangleRegion PlacedLocal(int idx) => rotatedVariants[idx][chosenRot[idx]].Local;
            Region PlacedRegion(int idx) => rotatedVariants[idx][chosenRot[idx]].Region;

            var occAll = new HashSet<Vector2Int>(PlacedLocal(core0).Occupied);
            var haloAll = new HashSet<Vector2Int>(PlacedLocal(core0).Halo);
            var core0Center = RegionCentroid(PlacedLocal(core0), Vector2Int.zero);

            // Step 1: core0 --(b0)--> leaf0 (with 4-way rotation of leaf0)
            if (!TryAttachSingleK32(regions, PlacedLocal(core0), rotatedVariants[leaf0], core0, leaf0, offsets[core0].Value,
                null, occAll, haloAll, bridges, usedCounts, prefDir, core0Center, random,
                out var leaf0Offset, out var leaf0Rot, out var landing0))
                continue;

            offsets[leaf0] = leaf0Offset;
            chosenRot[leaf0] = leaf0Rot;
            placedBridges.Add(landing0);
            RecordUse(usedCounts, landing0.Bridge.Option.Template);

            var haloExceptLeaf0 = new HashSet<Vector2Int>(haloAll);
            haloExceptLeaf0.UnionWith(landing0.Bridge.Halo);
            occAll.UnionWith(landing0.Bridge.Occupied);
            foreach (var p in PlacedLocal(leaf0).Occupied) occAll.Add(p + leaf0Offset);
            haloAll = new HashSet<Vector2Int>(haloExceptLeaf0);
            foreach (var p in PlacedLocal(leaf0).Halo) haloAll.Add(p + leaf0Offset);

            // Step 2: leaf0 --(b1)--> core1 (with 4-way rotation of core1, keeping core1 reasonably close to core0)
            if (!TryAttachSingleK32(regions, PlacedLocal(leaf0), rotatedVariants[core1], leaf0, core1, leaf0Offset,
                haloExceptLeaf0, occAll, haloAll, bridges, usedCounts, prefDir, core0Center, random,
                out var core1Offset, out var core1Rot, out var landing1))
                continue;

            offsets[core1] = core1Offset;
            chosenRot[core1] = core1Rot;
            placedBridges.Add(landing1);
            RecordUse(usedCounts, landing1.Bridge.Option.Template);

            HashSet<Vector2Int> BuildOcc()
            {
                var set = new HashSet<Vector2Int>();
                for (int i = 0; i < regions.Length; i++)
                    if (offsets[i].HasValue)
                        foreach (var p in PlacedLocal(i).Occupied) set.Add(p + offsets[i].Value);
                foreach (var br in placedBridges)
                    set.UnionWith(br.Bridge.Occupied);
                return set;
            }

            HashSet<Vector2Int> BuildHalo(int skipRegion = -1)
            {
                var set = new HashSet<Vector2Int>();
                for (int i = 0; i < regions.Length; i++)
                    if (i != skipRegion && offsets[i].HasValue)
                        foreach (var p in PlacedLocal(i).Halo) set.Add(p + offsets[i].Value);
                foreach (var br in placedBridges)
                    set.UnionWith(br.Bridge.Halo);
                return set;
            }

            // Step 3: dual-bridge close leaf1 on +side (fallback to unconstrained side)
            bool closedLeaf1 = TryCloseDualK32WithFallback(regions, PlacedLocal(core0), PlacedLocal(core1), rotatedVariants[leaf1],
                core0, core1, leaf1, offsets[core0].Value, core1Offset,
                BuildOcc(), BuildHalo(core0), BuildHalo(core1), BuildHalo(),
                bridges, usedCounts, +1, random, out var leaf1Offset, out var leaf1Rot, out var landing1U, out var landing1V);
            if (!closedLeaf1) continue;

            offsets[leaf1] = leaf1Offset;
            chosenRot[leaf1] = leaf1Rot;
            placedBridges.Add(landing1U);
            placedBridges.Add(landing1V);
            RecordUse(usedCounts, landing1U.Bridge.Option.Template);
            RecordUse(usedCounts, landing1V.Bridge.Option.Template);

            // Step 4: dual-bridge close leaf2 on -side (fallback to unconstrained side)
            bool closedLeaf2 = TryCloseDualK32WithFallback(regions, PlacedLocal(core0), PlacedLocal(core1), rotatedVariants[leaf2],
                core0, core1, leaf2, offsets[core0].Value, core1Offset,
                BuildOcc(), BuildHalo(core0), BuildHalo(core1), BuildHalo(),
                bridges, usedCounts, -1, random, out var leaf2Offset, out var leaf2Rot, out var landing2U, out var landing2V);
            if (!closedLeaf2) continue;

            offsets[leaf2] = leaf2Offset;
            chosenRot[leaf2] = leaf2Rot;
            placedBridges.Add(landing2U);
            placedBridges.Add(landing2V);

            strips = new List<Strip>();
            joins = new List<Join>();
            for (int i = 0; i < regions.Length; i++)
                TriangleAppendRegion(PlacedRegion(i), offsets[i].Value, strips, joins);
            foreach (var br in placedBridges)
                TriangleAppendBridge(br, strips, joins, versionRandom);
            return true;
        }

        return false;
    }

    private static bool TryAttachSingleK32(Region[] regions, TriangleRegion hostLocal, RotatedRegionVariant[] targetVariants,
        int hostIdx, int targetIdx, Vector2Int hostOffset, HashSet<Vector2Int> forbiddenHaloForBridge,
        HashSet<Vector2Int> occAll, HashSet<Vector2Int> haloAll,
        Template[] bridges, Dictionary<string, int> usedCounts, Vector2Int? prefDir, Vector2 anchorCenter, Random random,
        out Vector2Int targetOffset, out int targetRot, out TriangleLanding landing)
    {
        targetOffset = default;
        targetRot = 0;
        landing = default;
        var allOpts = TriangleBridgeOptions(bridges, usedCounts);
        var opts = TriangleOptionsForPair(allOpts, regions[hostIdx].Settings, regions[targetIdx].Settings);
        if (opts.Count == 0) return false;

        var orderedPorts = new List<TrianglePort>(hostLocal.Ports);
        TriangleShuffle(orderedPorts, random);
        if (prefDir.HasValue)
        {
            var d = prefDir.Value;
            orderedPorts.Sort((a, b) =>
            {
                int da = a.Direction.x * d.x + a.Direction.y * d.y;
                int db = b.Direction.x * d.x + b.Direction.y * d.y;
                return db.CompareTo(da);
            });
        }

        var bList = TriangleBridgeCandidatesForPorts(hostLocal, hostOffset, orderedPorts, opts,
            forbiddenHaloForBridge, Vector2Int.zero, occAll, random, true, 32, 36);
        var rotOrder = new List<int> { 0, 1, 2, 3 };
        TriangleShuffle(rotOrder, random);

        bool found = false;
        float bestDist = float.PositiveInfinity;
        int sampled = 0;

        foreach (var br in bList)
        {
            foreach (var exit in br.Exits)
            {
                var needDir = -exit.Direction;
                foreach (int rIdx in rotOrder)
                {
                    var tv = targetVariants[rIdx];
                    foreach (var port in tv.Local.Ports)
                    {
                        if (port.Direction != needDir) continue;
                        var offset = exit.Outside - port.Cell;
                        bool fits = true;
                        foreach (var c in tv.Local.Occupied)
                        {
                            var wp = c + offset;
                            if (occAll.Contains(wp) || haloAll.Contains(wp) || br.Occupied.Contains(wp))
                            {
                                fits = false;
                                break;
                            }
                        }
                        if (!fits) continue;
                        var center = RegionCentroid(tv.Local, offset);
                        float dist = Vector2.Distance(center, anchorCenter);
                        if (!found || dist < bestDist)
                        {
                            found = true;
                            bestDist = dist;
                            targetOffset = offset;
                            targetRot = rIdx;
                            landing = new TriangleLanding(br, exit, port.Move(offset));
                        }
                        if (++sampled >= 10) return true;
                        break;
                    }
                }
            }
        }
        return found;
    }

    private static bool TryCloseDualK32WithFallback(Region[] regions, TriangleRegion regU, TriangleRegion regV,
        RotatedRegionVariant[] leafVariants, int u, int v, int leaf,
        Vector2Int offsetU, Vector2Int offsetV,
        HashSet<Vector2Int> occAll, HashSet<Vector2Int> haloExceptU, HashSet<Vector2Int> haloExceptV, HashSet<Vector2Int> haloAll,
        Template[] bridges, Dictionary<string, int> usedCounts, int sideSign, Random random,
        out Vector2Int leafOffset, out int leafRot, out TriangleLanding landingU, out TriangleLanding landingV)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int curSide = attempt == 0 ? sideSign : 0;
            if (TryCloseDualK32(regions, regU, regV, leafVariants, u, v, leaf, offsetU, offsetV,
                occAll, haloExceptU, haloExceptV, haloAll, bridges, usedCounts, curSide, random,
                out leafOffset, out leafRot, out landingU, out landingV))
                return true;
        }
        leafOffset = default;
        leafRot = 0;
        landingU = landingV = default;
        return false;
    }

    private static bool TryCloseDualK32(Region[] regions, TriangleRegion regU, TriangleRegion regV,
        RotatedRegionVariant[] leafVariants, int u, int v, int leaf,
        Vector2Int offsetU, Vector2Int offsetV,
        HashSet<Vector2Int> occAll, HashSet<Vector2Int> haloExceptU, HashSet<Vector2Int> haloExceptV, HashSet<Vector2Int> haloAll,
        Template[] bridges, Dictionary<string, int> usedCounts, int sideSign, Random random,
        out Vector2Int leafOffset, out int leafRot, out TriangleLanding landingU, out TriangleLanding landingV)
    {
        leafOffset = default;
        leafRot = 0;
        landingU = landingV = default;

        var allOpts = TriangleBridgeOptions(bridges, usedCounts);
        var optsU = TriangleOptionsForPair(allOpts, regions[u].Settings, regions[leaf].Settings);
        var optsV = TriangleOptionsForPair(allOpts, regions[v].Settings, regions[leaf].Settings);
        if (optsU.Count == 0 || optsV.Count == 0) return false;

        var centerU = RegionCentroid(regU, offsetU);
        var centerV = RegionCentroid(regV, offsetV);
        float axisDx = centerV.x - centerU.x;
        float axisDy = centerV.y - centerU.y;
        float CrossScore(float px, float py) => (px - centerU.x) * axisDy - (py - centerU.y) * axisDx;

        List<TrianglePort> SortPorts(TriangleRegion reg, Vector2Int regOffset, Vector2 targetCenter, HashSet<Vector2Int> haloExcept)
        {
            var open = new List<TrianglePort>();
            foreach (var p in reg.Ports)
            {
                var wp = p.Move(regOffset).Outside;
                if (!occAll.Contains(wp) && !haloExcept.Contains(wp))
                    open.Add(p);
            }
            if (sideSign != 0)
            {
                var bySide = new List<TrianglePort>();
                foreach (var p in open)
                {
                    var wp = p.Move(regOffset).Outside;
                    if (sideSign * CrossScore(wp.x, wp.y) >= -2f)
                        bySide.Add(p);
                }
                if (bySide.Count >= 6) open = bySide;
            }
            open.Sort((a, b) =>
            {
                var wa = a.Move(regOffset).Outside;
                var wb = b.Move(regOffset).Outside;
                float da = Vector2.SqrMagnitude(new Vector2(wa.x - targetCenter.x, wa.y - targetCenter.y));
                float db = Vector2.SqrMagnitude(new Vector2(wb.x - targetCenter.x, wb.y - targetCenter.y));
                return da.CompareTo(db);
            });
            return open;
        }

        var portsU = SortPorts(regU, offsetU, centerV, haloExceptU);
        var portsV = SortPorts(regV, offsetV, centerU, haloExceptV);
        var candU = TriangleBridgeCandidatesForPorts(regU, offsetU, portsU, optsU, haloExceptU, Vector2Int.zero, occAll, random, true, 32, 36);
        var candV = TriangleBridgeCandidatesForPorts(regV, offsetV, portsV, optsV, haloExceptV, Vector2Int.zero, occAll, random, true, 32, 36);
        if (candU.Count == 0 || candV.Count == 0) return false;

        bool found = false;
        double bestScore = double.NegativeInfinity;
        int probes = 0;

        foreach (var bU in candU)
        {
            foreach (var bV in candV)
            {
                if (!TriangleHasCapacity(bU.Option.Template,
                    bU.Option.Template.FamilyId == bV.Option.Template.FamilyId ? 2 : 1, usedCounts)) continue;
                bool touch = false;
                foreach (var p in bV.Occupied) if (bU.Halo.Contains(p)) { touch = true; break; }
                if (touch) continue;

                foreach (var exitU in bU.Exits)
                {
                    if (occAll.Contains(exitU.Outside) || haloAll.Contains(exitU.Outside) || bV.Occupied.Contains(exitU.Outside)) continue;
                    foreach (var exitV in bV.Exits)
                    {
                        if (++probes > TriangleClosingProbes) break;
                        if (occAll.Contains(exitV.Outside) || haloAll.Contains(exitV.Outside) || bU.Occupied.Contains(exitV.Outside)) continue;
                        var key = (exitV.Outside - exitU.Outside, -exitU.Direction, -exitV.Direction);
                        for (int rIdx = 0; rIdx < leafVariants.Length; rIdx++)
                        {
                            var lv = leafVariants[rIdx];
                            if (!lv.PairLookup.TryGetValue(key, out var matches)) continue;
                            foreach (var (portU, portV) in matches)
                            {
                                var offset = exitU.Outside - portU.Cell;
                                bool fits = true;
                                foreach (var c in lv.Local.Occupied)
                                {
                                    var wp = c + offset;
                                    if (occAll.Contains(wp) || haloAll.Contains(wp) ||
                                        bU.Occupied.Contains(wp) || bV.Occupied.Contains(wp))
                                    {
                                        fits = false;
                                        break;
                                    }
                                }
                                if (!fits) continue;

                                var cNew = RegionCentroid(lv.Local, offset);
                                double sideBonus = sideSign != 0 ? System.Math.Sign(CrossScore(cNew.x, cNew.y)) * sideSign * 40d : 0d;
                                double distSpread = System.Math.Abs(
                                    Vector2.Distance(cNew, centerU) - Vector2.Distance(cNew, centerV));
                                double score = 100d + sideBonus - distSpread * 2d;
                                if (!found || score > bestScore)
                                {
                                    found = true;
                                    bestScore = score;
                                    leafOffset = offset;
                                    leafRot = rIdx;
                                    landingU = new TriangleLanding(bU, exitU, portU.Move(offset));
                                    landingV = new TriangleLanding(bV, exitV, portV.Move(offset));
                                }
                            }
                        }
                    }
                    if (probes > TriangleClosingProbes || (found && bestScore > 110d)) break;
                }
                if (probes > TriangleClosingProbes || (found && bestScore > 110d)) break;
            }
            if (probes > TriangleClosingProbes || (found && bestScore > 110d)) break;
        }

        return found;
    }

    private static List<TriangleBridge> TriangleBridgeCandidatesForPorts(TriangleRegion host, Vector2Int hostOffset,
        List<TrianglePort> ports, List<TriangleBridgeOption> options, HashSet<Vector2Int> thirdRegionHalo,
        Vector2Int thirdRegionOffset, HashSet<Vector2Int> otherBridgeHalo, Random random, bool weightedFamilies,
        int maxPortsToSearch, int maxBridgePlacements)
    {
        var result = new List<TriangleBridge>();
        var optionOrder = new List<TriangleBridgeOption>(options);
        var byRoot = new Dictionary<Template, List<TriangleBridgeOption>>();
        var roots = new List<Template>();
        if (weightedFamilies)
            foreach (var option in options)
            {
                if (!byRoot.TryGetValue(option.Template, out var familyOptions))
                {
                    byRoot.Add(option.Template, familyOptions = new List<TriangleBridgeOption>());
                    roots.Add(option.Template);
                }
                familyOptions.Add(option);
            }
        for (int p = 0; p < ports.Count && p < maxPortsToSearch; p++)
        {
            var port = ports[p].Move(hostOffset);
            if (TriangleBridgeBlocked(port.Outside, host, hostOffset, thirdRegionHalo, thirdRegionOffset, otherBridgeHalo))
                continue;

            if (weightedFamilies)
            {
                optionOrder.Clear();
                var rootOrder = new List<Template>(WeightedOrder(roots, random));
                foreach (var root in rootOrder)
                    TriangleShuffle(byRoot[root], random);
                for (int rotationOrAnchor = 0; optionOrder.Count < options.Count; rotationOrAnchor++)
                    foreach (var root in rootOrder)
                        if (rotationOrAnchor < byRoot[root].Count)
                            optionOrder.Add(byRoot[root][rotationOrAnchor]);
            }
            else TriangleShuffle(optionOrder, random);

            int placedForPort = 0;
            for (int i = 0; i < optionOrder.Count && i < TriangleOptionProbesPerPort; i++)
            {
                var option = optionOrder[i];
                var origin = port.Outside - option.Anchor;
                bool fits = true;
                foreach (var cell in option.Variant.Cells)
                {
                    if (!TriangleBridgeBlocked(origin + cell.Position, host, hostOffset,
                        thirdRegionHalo, thirdRegionOffset, otherBridgeHalo))
                        continue;
                    fits = false;
                    break;
                }
                if (!fits) continue;

                var exits = new List<TrianglePort>();
                foreach (var exit in option.Exits)
                {
                    var worldExit = exit.Move(origin);
                    if (!host.Halo.Contains(worldExit.Outside - hostOffset) &&
                        !TriangleBridgeBlocked(worldExit.Outside, host, hostOffset,
                            thirdRegionHalo, thirdRegionOffset, otherBridgeHalo))
                        exits.Add(worldExit);
                }
                if (exits.Count == 0) continue;

                TriangleShuffle(exits, random);
                result.Add(new TriangleBridge(option, port, origin, exits));
                if (result.Count >= maxBridgePlacements)
                    return result;
                if (++placedForPort >= TriangleOptionsPerPort)
                    break;
            }
        }
        return result;
    }
}
