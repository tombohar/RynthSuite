using System;
using System.Collections.Generic;
using MoonSharp.Interpreter;
using RynthCore.PluginSdk;

namespace RynthCore.Plugin.RynthLua;

/// <summary>
/// views.World (op level 4, Docs/RYNTHLUA_WINDOWS_DESIGN.md §11.1): markers a script puts in the 3D world.
///
///   views.World.Ring(id, where, radius [, colour [, opts]])     a ring on the ground (a low wall)
///   views.World.Pillar(id, where [, colour [, opts | height]])  a thin upright beam
///   views.World.Line(id, from, to [, colour [, opts | thickness]])
///   views.World.Label(id, where, text [, colour [, opts]])      text over an object or a place (engine op level 4)
///   views.World.Remove(id) -> removed     views.World.Clear()     views.World.Has(id)
///   views.World.Available (rings, lines, pillars can show)       views.World.LabelsAvailable
///
/// where: a world object (or its id: the marker follows it), a place { ns =, ew = [, z =] } (map
/// coordinates, as wo.Position's NS / EW) or { landblock =, x =, y = [, z =] } (landblock-local metres;
/// wo.Position itself works: Landcell, X, Y, Z). A place without z takes the player's height.
/// opts: thickness, height, lift (metres above the anchor), maxDistance (metres; 250 for markers, 60 for
/// labels), background (labels, default true).
///
/// Markers are kept: one call puts a marker up until it is removed, replaced (same id) or the script
/// stops. RynthLua submits them on every plugin tick (the engine clears its 3D marker buffers before each
/// tick), so no Lua runs per tick; the engine draws labels itself every frame (the world list,
/// ScriptWindows.cs), so they stay on a moving monster while the camera turns.
/// </summary>
public sealed partial class RynthLuaPlugin
{
    private readonly Dictionary<ScriptContext, WorldMarkerSet> _worlds = new();
    private HostWorldView? _worldView;
    private HostWorldSink? _worldSink;
    /// <summary>A script's labels changed (or a script with labels stopped): the world list is recorded again.</summary>
    private bool _worldLabelsChanged;

    // Defaults (metres).
    private const float RingThickness = 0.08f, RingHeight = 0.5f;
    private const float PillarRadius = 0.12f, PillarThickness = 0.12f, PillarHeight = 3f;
    private const float LineThickness = 0.06f, LineLift = 0.05f;
    private const float LabelObjectHeight = 2.2f, LabelPlaceHeight = 1.5f;
    private const uint DefaultMarkerColour = 0xFFFFFFFF;

    /// <summary>views.World.Available: the engine takes 3D markers from plugins.</summary>
    internal bool WorldAvailable => Host.HasNav3D;

    /// <summary>views.World.LabelsAvailable: the engine draws script labels (op level 4).</summary>
    internal bool WorldLabelsAvailable => UiAvailable && _uiOpLevel >= 4;

    private WorldMarkerSet WorldSet(ScriptContext ctx)
    {
        if (_worlds.TryGetValue(ctx, out WorldMarkerSet? set)) return set;
        set = new WorldMarkerSet(ctx.Name);
        _worlds[ctx] = set;
        ctx.OnStop.Add(() =>
        {
            // The script stopped: its markers go with it (and its labels, from the next submit).
            if (_worlds.Remove(ctx, out WorldMarkerSet? gone) && gone.LabelCount() > 0) _worldLabelsChanged = true;
        });
        return set;
    }

    private DynValue WorldTable(Script s, ScriptContext ctx)
    {
        var w = new Table(s);

        void Fn(string name, Func<DynValue[], DynValue> body)
        {
            w[name] = DynValue.NewCallback((c, a) =>
            {
                try { return body(LuaArgs.Of(a, w)); }
                catch (InterpreterException) { throw; }
                catch (Exception ex) { throw new ScriptRuntimeException($"views.World.{name}: {ex.Message}"); }
            });
        }

        Fn("Ring", args =>
        {
            var m = new WorldMarker { Id = MarkerId(args, "Ring"), Kind = WorldMarkerKind.Ring };
            m.A = AnchorArg(LuaArgs.At(args, 1), "Ring", "where");
            double r = LuaArgs.Num(LuaArgs.At(args, 2), double.NaN);
            if (!double.IsFinite(r) || r <= 0)
                throw new ScriptRuntimeException($"views.World.Ring: radius must be a number of metres above 0, not {DescribeValue(LuaArgs.At(args, 2))}");
            m.Radius = (float)Math.Clamp(r, 0.05, 100);
            m.Color = MarkerColour(LuaArgs.At(args, 3));
            Table? opts = OptsArg(LuaArgs.At(args, 4), "Ring");
            m.Thickness = OptNum(opts, "thickness", RingThickness, 0.01f, 5f);
            m.Height = OptNum(opts, "height", RingHeight, 0.05f, 50f);
            m.Lift = OptNum(opts, "lift", 0f, -50f, 50f);
            m.MaxDistance = OptNum(opts, "maxDistance", WorldMarkers.DefaultMaxDistance, 1f, WorldMarkers.MaxMaxDistance);
            return PutMarker(ctx, m);
        });
        Fn("Pillar", args =>
        {
            var m = new WorldMarker { Id = MarkerId(args, "Pillar"), Kind = WorldMarkerKind.Pillar };
            m.A = AnchorArg(LuaArgs.At(args, 1), "Pillar", "where");
            m.Color = MarkerColour(LuaArgs.At(args, 2));
            DynValue a3 = LuaArgs.At(args, 3);
            Table? opts = a3.Type == DataType.Number ? null : OptsArg(a3, "Pillar");
            m.Height = a3.Type == DataType.Number ? Clamp((float)a3.Number, PillarHeight, 0.1f, 100f) : OptNum(opts, "height", PillarHeight, 0.1f, 100f);
            m.Radius = OptNum(opts, "radius", PillarRadius, 0.02f, 5f);
            m.Thickness = OptNum(opts, "thickness", PillarThickness, 0.01f, 5f);
            m.Lift = OptNum(opts, "lift", 0f, -50f, 50f);
            m.MaxDistance = OptNum(opts, "maxDistance", WorldMarkers.DefaultMaxDistance, 1f, WorldMarkers.MaxMaxDistance);
            return PutMarker(ctx, m);
        });
        Fn("Line", args =>
        {
            var m = new WorldMarker { Id = MarkerId(args, "Line"), Kind = WorldMarkerKind.Line };
            m.A = AnchorArg(LuaArgs.At(args, 1), "Line", "from");
            m.B = AnchorArg(LuaArgs.At(args, 2), "Line", "to");
            m.Color = MarkerColour(LuaArgs.At(args, 3));
            DynValue a4 = LuaArgs.At(args, 4);
            Table? opts = a4.Type == DataType.Number ? null : OptsArg(a4, "Line");
            m.Thickness = a4.Type == DataType.Number ? Clamp((float)a4.Number, LineThickness, 0.01f, 5f) : OptNum(opts, "thickness", LineThickness, 0.01f, 5f);
            m.Lift = OptNum(opts, "lift", LineLift, -50f, 50f);
            m.MaxDistance = OptNum(opts, "maxDistance", WorldMarkers.DefaultMaxDistance, 1f, WorldMarkers.MaxMaxDistance);
            return PutMarker(ctx, m);
        });
        Fn("Label", args =>
        {
            if (!WorldLabelsAvailable)
                throw new ScriptRuntimeException($"views.World.Label needs a newer RynthCore engine (script windows op level 4; this engine has {UiOpLevel}); check views.World.LabelsAvailable");
            var m = new WorldMarker { Id = MarkerId(args, "Label"), Kind = WorldMarkerKind.Label };
            m.A = AnchorArg(LuaArgs.At(args, 1), "Label", "where");
            DynValue text = LuaArgs.At(args, 2);
            m.Text = text.IsNil() ? string.Empty : text.ToPrintString();
            if (m.Text.Length > MaxLabelText) m.Text = m.Text[..MaxLabelText];
            m.Color = MarkerColour(LuaArgs.At(args, 3));
            Table? opts = OptsArg(LuaArgs.At(args, 4), "Label");
            m.Height = OptNum(opts, "height", m.A.IsObject ? LabelObjectHeight : LabelPlaceHeight, -50f, 100f);
            m.MaxDistance = OptNum(opts, "maxDistance", WorldMarkers.DefaultLabelDistance, 1f, WorldMarkers.MaxMaxDistance);
            DynValue bg = opts?.Get("background") ?? DynValue.Nil;
            m.Background = bg.IsNil() || bg.CastToBool();
            WorldMarkerSet set = WorldSet(ctx);
            if (!set.TryGet(m.Id, out WorldMarker? old) || old.Kind != WorldMarkerKind.Label)
            {
                if (set.LabelCount() >= WorldMarkers.LabelsPerScript)
                    throw new ScriptRuntimeException($"views.World.Label: a script can keep at most {WorldMarkers.LabelsPerScript} labels; remove some first");
            }
            else if (SameLabel(old, m)) return DynValue.True;   // unchanged: no new world list
            return PutMarker(ctx, m);
        });
        Fn("Remove", args =>
        {
            string id = MarkerId(args, "Remove");
            bool removed = _worlds.TryGetValue(ctx, out WorldMarkerSet? set) && set.Remove(id);
            if (removed && set!.LabelsDirty) _worldLabelsChanged = true;
            return DynValue.NewBoolean(removed);
        });
        Fn("Clear", args =>
        {
            if (_worlds.TryGetValue(ctx, out WorldMarkerSet? set))
            {
                set.Clear();
                if (set.LabelsDirty) _worldLabelsChanged = true;
            }
            return DynValue.Nil;
        });
        Fn("Has", args =>
        {
            string id = MarkerId(args, "Has");
            return DynValue.NewBoolean(_worlds.TryGetValue(ctx, out WorldMarkerSet? set) && set.TryGet(id, out _));
        });

        var mt = new Table(s);
        mt["__index"] = DynValue.NewCallback((c, a) =>
        {
            string key = a.Count > 1 ? a[1].CastToString() ?? "" : "";
            return key switch
            {
                "Available" => DynValue.NewBoolean(WorldAvailable),
                "LabelsAvailable" => DynValue.NewBoolean(WorldLabelsAvailable),
                "Count" => DynValue.NewNumber(_worlds.TryGetValue(ctx, out WorldMarkerSet? set) ? set.Count : 0),
                _ => DynValue.Nil,
            };
        });
        w.MetaTable = mt;
        return DynValue.NewTable(w);
    }

    private const int MaxLabelText = 256;

    private static bool SameLabel(WorldMarker a, WorldMarker b) =>
        a.A.Equals(b.A) && a.Text == b.Text && a.Color == b.Color && a.Height == b.Height
        && a.MaxDistance == b.MaxDistance && a.Background == b.Background;

    private DynValue PutMarker(ScriptContext ctx, WorldMarker m)
    {
        WorldMarkerSet set = WorldSet(ctx);
        if (!set.Set(m))
            throw new ScriptRuntimeException($"a script can keep at most {WorldMarkers.MaxMarkersPerScript} world markers; remove some first (views.World.Remove / Clear)");
        if (set.LabelsDirty) _worldLabelsChanged = true;
        return DynValue.True;
    }

    /// <summary>A marker id: a string or a number (as its text); nil or "" is an error.</summary>
    private static string MarkerId(DynValue[] args, string fn)
    {
        DynValue v = LuaArgs.At(args, 0);
        string id = v.Type is DataType.String or DataType.Number ? v.ToPrintString() : string.Empty;
        if (id.Length == 0)
            throw new ScriptRuntimeException($"views.World.{fn} needs an id first (a string or a number), not {DescribeValue(v)}");
        return id.Length > 128 ? id[..128] : id;
    }

    private static uint MarkerColour(DynValue v) => v.IsNil() ? DefaultMarkerColour : LibraryImGuiValues.ColorU32(v);

    private static Table? OptsArg(DynValue v, string fn)
    {
        if (v.IsNil()) return null;
        if (v.Type == DataType.Table) return v.Table;
        throw new ScriptRuntimeException($"views.World.{fn}: the options must be a table ({{ height =, thickness =, ... }}), not {DescribeValue(v)}");
    }

    private static float OptNum(Table? opts, string key, float fallback, float min, float max)
    {
        if (opts == null) return fallback;
        DynValue v = opts.Get(key);
        if (v.IsNil()) return fallback;
        if (v.Type != DataType.Number)
            throw new ScriptRuntimeException($"option {key} must be a number, not {DescribeValue(v)}");
        return Clamp((float)v.Number, fallback, min, max);
    }

    private static float Clamp(float v, float fallback, float min, float max) =>
        float.IsFinite(v) ? Math.Clamp(v, min, max) : fallback;

    /// <summary>
    /// A marker's anchor: a world object or its id (followed), wo.Position / { landblock =, x =, y = [, z =] }
    /// (landblock-local metres), or { ns =, ew = [, z =] } (map coordinates).
    /// </summary>
    private static WorldAnchor AnchorArg(DynValue v, string fn, string what)
    {
        if (v.Type == DataType.Number)
        {
            double d = v.Number;
            if (double.IsFinite(d) && d >= 1 && d <= uint.MaxValue && Math.Floor(d) == d) return WorldAnchor.Object((uint)d);
        }
        else if (v.Type == DataType.Table)
        {
            Table t = v.Table;
            DynValue id = t.Get("Id");
            if (id.Type == DataType.Number && id.Number >= 1 && id.Number <= uint.MaxValue && Math.Floor(id.Number) == id.Number)
                return WorldAnchor.Object((uint)id.Number);
            bool hasZ = TryField(t, "z", "Z", out double z);
            if (TryField(t, "landblock", "Landblock", out double lb) || TryField(t, "landcell", "Landcell", out lb))
            {
                if (lb >= 1 && lb <= uint.MaxValue && Math.Floor(lb) == lb
                    && TryField(t, "x", "X", out double x) && TryField(t, "y", "Y", out double y))
                    return WorldAnchor.Place((uint)lb, (float)x, (float)y, (float)z, hasZ);
            }
            else if (TryField(t, "ns", "NS", out double ns) && TryField(t, "ew", "EW", out double ew)
                     && WorldAnchor.FromCoords(ns, ew, (float)z, hasZ, out WorldAnchor place))
            {
                return place;
            }
        }
        throw new ScriptRuntimeException(
            $"views.World.{fn}: {what} must be a world object (or its id), {{ ns =, ew = [, z =] }} or {{ landblock =, x =, y = [, z =] }}, not {DescribeValue(v)}");
    }

    private static bool TryField(Table t, string lower, string upper, out double d)
    {
        DynValue v = t.Get(lower);
        if (v.IsNil()) v = t.Get(upper);
        d = v.Type == DataType.Number ? v.Number : double.NaN;
        return double.IsFinite(d);
    }

    // ── The world list: the labels, for the engine to draw every frame ──────

    private WorldListBody? _worldList;
    private bool _worldEverSubmitted;
    private byte[] _worldScratch = new byte[256];

    /// <summary>
    /// When a label changed (or a script with labels stopped): the world list again, sent with the next
    /// submit if its bytes differ. No labels left: the list leaves the submit, and the engine drops them.
    /// Pump thread, before SubmitHuds.
    /// </summary>
    private void RecordWorldList()
    {
        if (!_worldLabelsChanged) return;
        _worldLabelsChanged = false;
        foreach (WorldMarkerSet set in _worlds.Values) set.LabelsDirty = false;
        int n = WorldMarkers.EncodeWorldList(_worlds.Values, ref _worldScratch, _maxBytes);
        if (n == 0)
        {
            if (_worldList != null)
            {
                _worldList = null;
                _hudSetChanged = true;   // a submit without it
            }
            return;
        }
        _worldList ??= new WorldListBody();
        if (_worldList.Length == n && _worldScratch.AsSpan(0, n).SequenceEqual(_worldList.Body.AsSpan(0, n))) return;
        (_worldList.Body, _worldScratch) = (_worldScratch, _worldList.Body);
        _worldList.Length = n;
        _worldList.ListSeq++;
        _worldList.Dirty = true;
    }

    // ── Every tick: the markers into the engine's 3D buffers ────────────────

    /// <summary>After the scripts and the hud passes, inside the engine's Nav3D frame for this tick.</summary>
    private void TickWorld()
    {
        if (_worlds.Count == 0 || !Host.HasNav3D) return;
        WorldMarkers.Emit(_worlds.Values, _worldView ??= new HostWorldView(this), _worldSink ??= new HostWorldSink(Host));
    }

    /// <summary>The game's positions: the player's pose (none in portal space), an object's live position.</summary>
    private sealed class HostWorldView : IWorldView
    {
        private readonly RynthLuaPlugin _p;

        public HostWorldView(RynthLuaPlugin p) => _p = p;

        public bool TryPlayer(out uint cell, out float x, out float y, out float z)
        {
            x = y = z = 0;
            cell = 0;
            RynthCoreHost h = _p.Host;
            if (!h.HasGetPlayerPose || (h.HasIsPortaling && h.IsPortaling())) return false;
            return h.TryGetPlayerPose(out cell, out x, out y, out z, out _, out _, out _, out _) && (cell >> 16) != 0;
        }

        public bool TryObject(uint id, out uint cell, out float x, out float y, out float z)
        {
            cell = 0;
            x = y = z = 0;
            if (!_p.WorldTryGetPosition(id, out WorldPos p)) return false;
            cell = p.Cell;
            x = p.X;
            y = p.Y;
            z = p.Z;
            return true;
        }
    }

    private sealed class HostWorldSink : IWorldSink
    {
        private readonly RynthCoreHost _h;

        public HostWorldSink(RynthCoreHost h) => _h = h;

        public void Ring(float x, float y, float z, float radius, float thickness, float height, uint argb) =>
            _h.Nav3DAddRingEx(x, y, z, radius, thickness, height, argb);

        public void Line(float x1, float y1, float z1, float x2, float y2, float z2, float thickness, uint argb) =>
            _h.Nav3DAddLine(x1, y1, z1, x2, y2, z2, thickness, argb);
    }
}
