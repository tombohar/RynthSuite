using System;
using System.Collections.Generic;

namespace RynthCore.Plugin.RynthLua;

/// <summary>What a views.World marker is (op level 4, Docs/RYNTHLUA_WINDOWS_DESIGN.md §11).</summary>
internal enum WorldMarkerKind : byte { Ring, Line, Pillar, Label }

/// <summary>
/// Where a marker is: an object it follows (its position read every tick), or a place in AC's
/// landblock-local frame (x east, y north, z up, metres). A place given without a height takes the
/// player's (a spot on flat ground, a map coordinate).
/// </summary>
internal readonly struct WorldAnchor
{
    public readonly uint ObjectId;
    /// <summary>A place's landblock, 0xXXYY (the high word of its cell id).</summary>
    public readonly uint Landblock;
    public readonly float X, Y, Z;
    public readonly bool HasZ;

    private WorldAnchor(uint objectId, uint landblock, float x, float y, float z, bool hasZ)
    {
        ObjectId = objectId;
        Landblock = landblock;
        X = x;
        Y = y;
        Z = z;
        HasZ = hasZ;
    }

    public bool IsObject => ObjectId != 0;

    public static WorldAnchor Object(uint id) => new(id, 0, 0, 0, 0, true);

    /// <summary>A place: <paramref name="landblock"/> 0xXXYY, or a whole cell id (its high word is used).</summary>
    public static WorldAnchor Place(uint landblock, float x, float y, float z, bool hasZ)
    {
        if (landblock > 0xFFFF) landblock >>= 16;
        return new WorldAnchor(0, landblock, x, y, hasZ ? z : 0, hasZ);
    }

    /// <summary>
    /// A map coordinate (north/south, east/west as AC shows them, south and west negative): the same
    /// basis as wo.Position's NS / EW and RynthAi's nav points. False when it is off the map.
    /// </summary>
    public static bool FromCoords(double ns, double ew, float z, bool hasZ, out WorldAnchor anchor)
    {
        anchor = default;
        if (!double.IsFinite(ns) || !double.IsFinite(ew)) return false;
        double gx = (ew * 10.0 + 1019.5) * 24.0;   // metres east of the map's west edge
        double gy = (ns * 10.0 + 1019.5) * 24.0;
        if (gx < 0 || gy < 0 || gx >= 256 * WorldMarkers.LandblockSize || gy >= 256 * WorldMarkers.LandblockSize) return false;
        int lbx = (int)(gx / WorldMarkers.LandblockSize), lby = (int)(gy / WorldMarkers.LandblockSize);
        anchor = Place((uint)((lbx << 8) | lby), (float)(gx - lbx * WorldMarkers.LandblockSize),
            (float)(gy - lby * WorldMarkers.LandblockSize), z, hasZ);
        return true;
    }
}

/// <summary>One marker a script keeps. Sizes are metres; colours 0xAABBGGRR (ImGui's, as every RynthLua colour).</summary>
internal sealed class WorldMarker
{
    public required string Id;
    public WorldMarkerKind Kind;
    public WorldAnchor A;
    /// <summary>A line's far end.</summary>
    public WorldAnchor B;
    public float Radius;
    public float Thickness;
    /// <summary>A ring's wall height, a pillar's height; a label: metres above its anchor.</summary>
    public float Height;
    /// <summary>Metres above the anchor the ring, pillar or line starts (labels use Height).</summary>
    public float Lift;
    public float MaxDistance;
    public uint Color;
    /// <summary>A label's text (icons too: views.Icons glyphs).</summary>
    public string Text = string.Empty;
    /// <summary>A label: a dark plate behind the text.</summary>
    public bool Background = true;
}

/// <summary>Where the emitter reads positions from (the host in the game, stand-ins in the offline tests).</summary>
internal interface IWorldView
{
    /// <summary>The player's cell and landblock-local position; false in portal space or before login.</summary>
    bool TryPlayer(out uint cell, out float x, out float y, out float z);

    /// <summary>An object's cell and landblock-local position; false when it is gone or unknown.</summary>
    bool TryObject(uint id, out uint cell, out float x, out float y, out float z);
}

/// <summary>The engine's Nav3D buffers: x east, y up, z north, in the player's landblock; colours 0xAARRGGBB.</summary>
internal interface IWorldSink
{
    void Ring(float x, float y, float z, float radius, float thickness, float height, uint argb);
    void Line(float x1, float y1, float z1, float x2, float y2, float z2, float thickness, uint argb);
}

/// <summary>One script's markers, in the order they were first put up (a replaced id keeps its place).</summary>
internal sealed class WorldMarkerSet
{
    public readonly string Script;
    public readonly List<WorldMarker> Order = new();
    private readonly Dictionary<string, WorldMarker> _byId = new(StringComparer.Ordinal);
    /// <summary>A label was added, changed or removed since the world list was last recorded.</summary>
    public bool LabelsDirty;

    public WorldMarkerSet(string script) => Script = script;

    public int Count => Order.Count;

    public bool TryGet(string id, out WorldMarker marker) => _byId.TryGetValue(id, out marker!);

    /// <summary>Adds or replaces a marker by id. False (nothing changed) when the set is full and the id is new.</summary>
    public bool Set(WorldMarker m)
    {
        if (_byId.TryGetValue(m.Id, out WorldMarker? old))
        {
            Order[Order.IndexOf(old)] = m;
            _byId[m.Id] = m;
            if (old.Kind == WorldMarkerKind.Label || m.Kind == WorldMarkerKind.Label) LabelsDirty = true;
            return true;
        }
        if (Order.Count >= WorldMarkers.MaxMarkersPerScript) return false;
        Order.Add(m);
        _byId[m.Id] = m;
        if (m.Kind == WorldMarkerKind.Label) LabelsDirty = true;
        return true;
    }

    public bool Remove(string id)
    {
        if (!_byId.Remove(id, out WorldMarker? m)) return false;
        Order.Remove(m);
        if (m.Kind == WorldMarkerKind.Label) LabelsDirty = true;
        return true;
    }

    public void Clear()
    {
        foreach (WorldMarker m in Order)
            if (m.Kind == WorldMarkerKind.Label) { LabelsDirty = true; break; }
        Order.Clear();
        _byId.Clear();
    }

    public int LabelCount()
    {
        int n = 0;
        foreach (WorldMarker m in Order) if (m.Kind == WorldMarkerKind.Label) n++;
        return n;
    }
}

/// <summary>
/// Puts every script's rings, lines and pillars into the engine's Nav3D buffers for one tick. The
/// buffers are shared with RynthAi's route markers and RynthVision (256 rings, 512 lines a tick), so
/// scripts get well under that: 32 rings and 64 lines each, 64 and 128 in all (a pillar is a ring).
/// Markers out of reach (more than two landblocks off, past their distance) or whose object is gone
/// are skipped this tick and kept.
/// </summary>
internal static class WorldMarkers
{
    public const float LandblockSize = 192f;
    public const int MaxMarkersPerScript = 256;
    public const int RingsPerScript = 32, LinesPerScript = 64;
    public const int RingsInAll = 64, LinesInAll = 128;
    public const int LabelsPerScript = 64, LabelsInAll = 256;
    public const float DefaultMaxDistance = 250f, MaxMaxDistance = 1000f;
    public const float DefaultLabelDistance = 60f;

    /// <summary>The rings and lines drawn this tick (tests and diagnostics).</summary>
    public struct Counts
    {
        public int Rings, Lines, Skipped;
    }

    public static Counts Emit(IEnumerable<WorldMarkerSet> sets, IWorldView view, IWorldSink sink)
    {
        var counts = new Counts();
        if (!view.TryPlayer(out uint pcell, out float px, out float py, out float pz)) return counts;
        uint plb = pcell >> 16;
        if (plb == 0) return counts;
        foreach (WorldMarkerSet set in sets)
        {
            int rings = 0, lines = 0;
            foreach (WorldMarker m in set.Order)
            {
                if (m.Kind == WorldMarkerKind.Label) continue;   // the engine draws those (the world list)
                bool ring = m.Kind != WorldMarkerKind.Line;
                if (ring ? rings >= RingsPerScript || counts.Rings >= RingsInAll : lines >= LinesPerScript || counts.Lines >= LinesInAll)
                {
                    counts.Skipped++;
                    continue;
                }
                if (!Resolve(m.A, view, plb, pz, out float ax, out float ay, out float az)
                    || !InReach(ax, ay, az, px, py, pz, m.MaxDistance))
                {
                    counts.Skipped++;
                    continue;
                }
                uint argb = Argb(m.Color);
                if (ring)
                {
                    // Nav3D: x east, y up, z north.
                    sink.Ring(ax, az + m.Lift, ay, m.Radius, m.Thickness, m.Height, argb);
                    rings++;
                    counts.Rings++;
                    continue;
                }
                if (!Resolve(m.B, view, plb, pz, out float bx, out float by, out float bz))
                {
                    counts.Skipped++;
                    continue;
                }
                sink.Line(ax, az + m.Lift, ay, bx, bz + m.Lift, by, m.Thickness, argb);
                lines++;
                counts.Lines++;
            }
        }
        return counts;
    }

    /// <summary>
    /// An anchor in the player's landblock frame (x east, y north, z up). False when it can't be placed:
    /// its object is gone, or it is more than two landblocks from the player's.
    /// </summary>
    public static bool Resolve(in WorldAnchor a, IWorldView view, uint playerLandblock, float playerZ,
        out float x, out float y, out float z)
    {
        x = y = z = 0;
        uint lb;
        if (a.IsObject)
        {
            if (!view.TryObject(a.ObjectId, out uint cell, out x, out y, out z)) return false;
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) return false;
            lb = cell >> 16;
        }
        else
        {
            lb = a.Landblock;
            x = a.X;
            y = a.Y;
            z = a.HasZ ? a.Z : playerZ;
        }
        if (!Offset(playerLandblock, lb, out float ox, out float oy)) return false;
        x += ox;
        y += oy;
        return true;
    }

    /// <summary>Metres from one landblock's frame to another's (0xXXYY); false past two landblocks or for landblock 0.</summary>
    public static bool Offset(uint fromLandblock, uint toLandblock, out float ox, out float oy)
    {
        int dx = (int)((toLandblock >> 8) & 0xFF) - (int)((fromLandblock >> 8) & 0xFF);
        int dy = (int)(toLandblock & 0xFF) - (int)(fromLandblock & 0xFF);
        ox = dx * LandblockSize;
        oy = dy * LandblockSize;
        return toLandblock != 0 && Math.Abs(dx) <= 2 && Math.Abs(dy) <= 2;
    }

    private static bool InReach(float x, float y, float z, float px, float py, float pz, float max)
    {
        float dx = x - px, dy = y - py, dz = z - pz;
        return dx * dx + dy * dy + dz * dz <= max * max;
    }

    /// <summary>0xAABBGGRR (ImGui's) as 0xAARRGGBB (D3D9's, the Nav3D API's).</summary>
    public static uint Argb(uint abgr) =>
        (abgr & 0xFF00FF00u) | ((abgr & 0xFFu) << 16) | ((abgr >> 16) & 0xFFu);

    /// <summary>
    /// The world list's body (op level 4): one WorldLabel op per label (64 a script, 256 in all), then
    /// End; within <paramref name="maxBytes"/> (labels past it wait until others go). Returns the length,
    /// 0 when there are no labels. The engine projects and draws them every frame (ScriptWorldLabels).
    /// </summary>
    public static int EncodeWorldList(IEnumerable<WorldMarkerSet> sets, ref byte[] buf, int maxBytes)
    {
        int pos = 0, all = 0;
        foreach (WorldMarkerSet set in sets)
        {
            int mine = 0;
            foreach (WorldMarker m in set.Order)
            {
                if (m.Kind != WorldMarkerKind.Label || m.Text.Length == 0) continue;
                if (mine >= LabelsPerScript || all >= LabelsInAll) break;
                byte[] text = System.Text.Encoding.UTF8.GetBytes(m.Text);
                int n = HudFormat.CutUtf8(text, HudFormat.MaxString);
                int size = 4 + 1 + 4 + 12 + 4 + 2 + n + 8 + 1;
                if (pos + size > maxBytes - 4) break;
                if (buf.Length < pos + size + 4) Array.Resize(ref buf, Math.Max(buf.Length * 2, pos + size + 4));
                Span<byte> b = buf.AsSpan(pos);
                b[0] = HudFormat.OpWorldLabel;
                b[1] = 0;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b[2..], (ushort)(size - 4));
                int at = 4;
                b[at++] = m.A.IsObject ? (byte)0 : (byte)1;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b[at..], m.A.IsObject ? m.A.ObjectId : m.A.Landblock); at += 4;
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b[at..], Fin(m.A.X)); at += 4;
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b[at..], Fin(m.A.Y)); at += 4;
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b[at..], Fin(m.A.Z)); at += 4;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b[at..], m.Color); at += 4;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(b[at..], (ushort)n); at += 2;
                text.AsSpan(0, n).CopyTo(b[at..]); at += n;
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b[at..], Fin(m.Height)); at += 4;
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(b[at..], Fin(m.MaxDistance)); at += 4;
                b[at] = (byte)((m.Background ? HudFormat.WorldLabelBackground : 0) | (!m.A.IsObject && !m.A.HasZ ? HudFormat.WorldLabelNoZ : 0));
                pos += size;
                mine++;
                all++;
            }
        }
        if (pos == 0) return 0;
        if (buf.Length < pos + 4) Array.Resize(ref buf, pos + 4);
        buf.AsSpan(pos, 4).Clear();   // End
        return pos + 4;
    }

    private static float Fin(float v) => float.IsFinite(v) ? v : 0f;
}

/// <summary>RynthLua's world list as the submit carries it: a window with HudFormat.FlagWorld (op level 4).</summary>
internal sealed class WorldListBody
{
    public static readonly byte[] KeyUtf8 = System.Text.Encoding.UTF8.GetBytes("RynthLua/~world");
    public byte[] Body = new byte[256];
    public int Length;
    public uint ListSeq;
    /// <summary>The engine doesn't have this body yet.</summary>
    public bool Dirty = true;
    /// <summary>The last WriteSubmit carried the body.</summary>
    public bool InSubmit;
}
