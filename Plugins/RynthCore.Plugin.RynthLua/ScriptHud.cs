using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using MoonSharp.Interpreter;

namespace RynthCore.Plugin.RynthLua;

/// <summary>
/// One script window (a "hud", UB's name): its properties, its render events, the display
/// list its last good render pass recorded, and the input results waiting for the next pass.
/// Pump thread only. Design: Docs/RYNTHLUA_WINDOWS_DESIGN.md §1.2, §2, §4.2.
/// </summary>
internal sealed class ScriptHud
{
    public readonly ScriptContext Ctx;
    public readonly string Name;
    /// <summary>"RynthLua/&lt;script&gt;/&lt;hud&gt;": the engine's window key (saved placement).</summary>
    public readonly string Key;
    public readonly byte[] KeyUtf8;
    /// <summary>FNV-1a of <see cref="KeyUtf8"/>: events carry it.</summary>
    public readonly uint Hash;
    public readonly ScriptEvent OnRender;
    public readonly ScriptEvent OnPreRender;
    /// <summary>Fired (queued as script threads) whenever Visible actually changes, whoever changed it.</summary>
    public readonly ScriptEvent OnShow;
    public readonly ScriptEvent OnHide;

    public string Title;
    public bool Visible;
    public bool Disposed;
    public string? LastError;
    /// <summary>The hud's Lua table (views module), made on first use.</summary>
    public DynValue? LuaObject;

    // Window properties (the header of every submit; later slices set them).
    public bool ShowInBar = true;
    public bool ChromeNone = false;
    public bool ClickThrough = false;
    public bool NoBackground = false;
    public bool NoScrollbar = false;
    public bool NoScrollWithMouse = false;
    /// <summary>No ↗: the window can't pop out of the game window (a bare, Chrome "none", one never can).</summary>
    public bool NoPopOut = false;
    /// <summary>Panel logical units; 0 = the engine's default. Persistent.</summary>
    public Vector2 DefaultSize = Vector2.Zero;
    public Vector2 MinSize = Vector2.Zero;
    /// <summary>hud.WindowSettings as the script last set it (ImGuiWindowFlags); the honoured bits are mapped onto the fields above.</summary>
    public long WindowSettings;
    /// <summary>The "flags ignored" warning was printed (once per hud).</summary>
    public bool WindowSettingsWarned;
    /// <summary>Per-pass requests (SetNextWindow*), NaN = none; reset at the start of every pass.</summary>
    public Vector2 RequestSize = HudFormat.NoRequest;
    public Vector2 RequestPos = HudFormat.NoRequest;
    /// <summary>RequestPos is a FirstUseEver default position (used only when nothing is saved).</summary>
    public bool PosIsDefault;
    /// <summary>The header last accepted by the engine (PropsDirty when the current one differs).</summary>
    public HudHeader SubmittedHeader;
    public bool HeaderSubmitted;

    // Scheduling
    public long NextPassAt;
    /// <summary>A pass is due on the next tick whatever the rate: input arrived, or just shown.</summary>
    public bool PassNow;
    public int ErrorStreak;
    public long LastErrorPrintAt;
    /// <summary>Set when the hud becomes visible; cleared after its next successful pass.</summary>
    public bool FirstPassSinceShown;
    /// <summary>At least one pass has succeeded.</summary>
    public bool EverPassed;
    /// <summary>Passes per second while visible (the views module sets it; 20 = decision 5).</summary>
    public int RefreshRate = 20;

    // The last good list (Body) and whether the engine needs it (again).
    public byte[] Body = new byte[1024];
    public int BodyLength;
    public byte[] Scratch = new byte[1024];
    public int ScratchLength;
    public int OpCount;
    public uint ListSeq;
    public bool BodyDirty = true;
    /// <summary>The last WriteSubmit carried this hud's body (false: sent "unchanged", it goes in a later submit).</summary>
    public bool BodyInSubmit;
    public bool PropsDirty = true;

    // Results from the engine, applied by the next pass.
    public readonly Dictionary<uint, int> Clicks = new();
    public readonly Dictionary<uint, bool> Bools = new();
    public readonly Dictionary<uint, int> Ints = new();
    public readonly Dictionary<uint, float> Floats = new();
    public readonly Dictionary<uint, (string Text, bool Submitted)> Texts = new();
    /// <summary>CollapsingHeader / TreeNode open states the player set. Persistent (pruned to the keys a pass drew).</summary>
    public readonly Dictionary<uint, bool> OpenStates = new();
    /// <summary>
    /// Sortable tables' sorts as the engine last reported them (column * 4 + direction, -1 none), by
    /// table key, and the tables whose sort changed since the script last read it (TableGetSortSpecs'
    /// SpecsDirty). Persistent and not pruned: a table on a hidden tab keeps its sort.
    /// </summary>
    public readonly Dictionary<uint, int> TableSorts = new();
    public readonly HashSet<uint> SortsDirty = new();
    /// <summary>
    /// Op level 4: items the engine last reported hovered (IsItemHovered; pruned to the keys a pass drew),
    /// and the clicks it reported that no pass has taken yet (HudFormat.Item* bits; IsItemClicked).
    /// </summary>
    public readonly HashSet<uint> ItemHover = new();
    public readonly Dictionary<uint, byte> ItemClicks = new();
    /// <summary>The "IsItemHovered needs a widget with an ID" note was printed (once per hud).</summary>
    public bool ItemStateWarned;
    /// <summary>
    /// Op level 4: popups the script opened or closed from code (OpenPopup / CloseCurrentPopup), by key.
    /// A request rides on the popup's op until the engine reports the popup open (or closed).
    /// </summary>
    public readonly Dictionary<uint, PopupRequests> Popups = new();
    /// <summary>
    /// Op level 4, canvases with an id: clicks no pass has taken yet (canvas units, button), where the
    /// mouse is over one (only for canvases the script asked GetCanvasHover about: CanvasHoverWanted).
    /// </summary>
    public readonly Dictionary<uint, Queue<(float X, float Y, int Button)>> CanvasClicks = new();
    public readonly Dictionary<uint, (float X, float Y)> CanvasHover = new();
    public readonly HashSet<uint> CanvasHoverWanted = new();
    /// <summary>
    /// Op level 5: payloads dropped on this hud's targets that no pass has taken yet (by target key), the
    /// sources the engine reports dragged now, and each source's payload as the last pass recorded it
    /// (GetDragDropPayload).
    /// </summary>
    public readonly Dictionary<uint, List<HudDrop>> Drops = new();
    public readonly HashSet<uint> Dragging = new();
    public readonly Dictionary<uint, (string Type, string Data)> DragPayloads = new();
    /// <summary>The "an animation had nothing after it" note was printed (once per hud).</summary>
    public bool AnimWarned;
    /// <summary>The window's last reported geometry (Geometry events).</summary>
    public HudGeometry Geometry;
    /// <summary>The first event seq not yet reflected in a recorded list (0 = none).</summary>
    public uint FirstUnappliedSeq;
    public bool ConsumedInput;
    public readonly HashSet<uint> SeenKeys = new();
    public bool DuplicateWarned;
    /// <summary>The "left N scope(s) open" warning was printed (once per hud).</summary>
    public bool ScopeWarned;

    public ScriptHud(ScriptContext ctx, string name, string key, ScriptEvent onRender, ScriptEvent onPreRender)
    {
        Ctx = ctx;
        Name = name;
        Key = key;
        KeyUtf8 = Encoding.UTF8.GetBytes(key);
        Hash = HudFormat.Fnv1a(KeyUtf8);
        Title = name;
        OnRender = onRender;
        OnPreRender = onPreRender;
        OnShow = ctx.Event($"Hud:{name}:OnShow");
        OnHide = ctx.Event($"Hud:{name}:OnHide");
    }

    /// <summary>
    /// An event the next pass applies. The lowest seq is kept: the engine's queue isn't in seq
    /// order (a coalesced click takes a new seq where it sits), and the AckSeq must stay below
    /// every event a pass hasn't taken yet.
    /// </summary>
    public void NoteUnapplied(uint seq)
    {
        if (FirstUnappliedSeq == 0 || seq < FirstUnappliedSeq) FirstUnappliedSeq = seq;
        PassNow = true;
    }

    /// <summary>Drops the transient results (clicks and values) and releases the AckSeq hold. Open states stay.</summary>
    public void DropPendingInput()
    {
        Clicks.Clear();
        Bools.Clear();
        Ints.Clear();
        Floats.Clear();
        Texts.Clear();
        ItemClicks.Clear();
        CanvasClicks.Clear();
        Drops.Clear();
        FirstUnappliedSeq = 0;
        ConsumedInput = false;
    }

    /// <summary>The window flags this hud's header carries now.</summary>
    public uint HeaderFlags()
    {
        uint f = 0;
        if (Visible) f |= HudFormat.FlagVisible;
        if (ShowInBar) f |= HudFormat.FlagShowInBar;
        if (ChromeNone) f |= HudFormat.FlagChromeNone;
        if (ClickThrough) f |= HudFormat.FlagClickThrough;
        if (NoBackground) f |= HudFormat.FlagNoBackground;
        if (NoScrollbar) f |= HudFormat.FlagNoScrollbar;
        if (NoScrollWithMouse) f |= HudFormat.FlagNoScrollWithMouse;
        if (NoPopOut) f |= HudFormat.FlagNoPopOut;
        if (LastError != null) f |= HudFormat.FlagHasError;
        if (PosIsDefault && !HudFormat.IsNone(RequestPos)) f |= HudFormat.FlagPosIsDefault;
        return f;
    }

    public HudHeader Header() => new(Title, HeaderFlags(), DefaultSize, MinSize, RequestSize, RequestPos, LastError);
}

/// <summary>A payload dropped on one of a hud's targets (op level 5, a Drop event).</summary>
internal readonly record struct HudDrop(uint SourceWindow, uint SourceKey, float X, float Y, string Type, string Data);

/// <summary>A popup's open and close requests from code (op level 4); a number the engine acts on once.</summary>
internal sealed class PopupRequests
{
    public ushort Open, Close;
    /// <summary>OpenPopup was called and the engine hasn't reported the popup open yet.</summary>
    public bool PendingOpen;
    /// <summary>CloseCurrentPopup was called and the engine hasn't reported the popup closed yet.</summary>
    public bool PendingClose;
}

/// <summary>The window's geometry from the engine: logical units at UI scale 1, measured in the panel's body region.</summary>
internal struct HudGeometry
{
    public Vector2 WindowPos;
    public Vector2 WindowSize;
    public Vector2 ContentAvail;
    public Vector2 CursorStart;
    public bool Focused;
    public bool Hovered;
    /// <summary>At least one Geometry event arrived.</summary>
    public bool Known;
}

/// <summary>A snapshot of the fields a submit's window header carries (for change detection).</summary>
internal readonly struct HudHeader
{
    public readonly string Title;
    public readonly uint Flags;
    public readonly Vector2 DefaultSize, MinSize, RequestSize, RequestPos;
    public readonly string? Error;

    public HudHeader(string title, uint flags, Vector2 defaultSize, Vector2 minSize, Vector2 requestSize, Vector2 requestPos, string? error)
    {
        Title = title;
        Flags = flags;
        DefaultSize = defaultSize;
        MinSize = minSize;
        RequestSize = requestSize;
        RequestPos = requestPos;
        Error = error;
    }

    public bool SameAs(in HudHeader o) =>
        Flags == o.Flags && string.Equals(Title, o.Title, StringComparison.Ordinal)
        && string.Equals(Error, o.Error, StringComparison.Ordinal)
        && Same(DefaultSize, o.DefaultSize) && Same(MinSize, o.MinSize)
        && Same(RequestSize, o.RequestSize) && Same(RequestPos, o.RequestPos);

    /// <summary>Bitwise, so NaN (= none) equals NaN.</summary>
    private static bool Same(Vector2 a, Vector2 b) =>
        BitConverter.SingleToInt32Bits(a.X) == BitConverter.SingleToInt32Bits(b.X)
        && BitConverter.SingleToInt32Bits(a.Y) == BitConverter.SingleToInt32Bits(b.Y);
}

/// <summary>
/// Display-list format 1 (Docs/RYNTHLUA_WINDOWS_DESIGN.md §4.2): the byte layout both sides
/// agree on. Little-endian. The engine's DisplayListParser.cs is the source of truth.
/// </summary>
internal static class HudFormat
{
    public const uint Magic = 0x31575352;          // 'RSW1'
    public const ushort FormatVersion = 1;
    /// <summary>
    /// The op level this recorder writes (UiGetInfo OpLevel): 2 adds Image, ImageButton, InputInt,
    /// InputFloat, DragInt and DragFloat within format 1. An engine reporting less (0 on engines
    /// before 2026-09-30) would skip those ops, so the imgui functions refuse to record them.
    /// </summary>
    public const ushort OpLevel = 5;
    public const uint BodyUnchanged = 0xFFFFFFFF;
    public const int MaxString = 4096;
    public const int MaxStr8 = 128;
    public const int MaxErrorText = 1024;
    public const int MaxComboItems = 512;
    public const int MaxPayload = ushort.MaxValue;
    public const byte OpHasBlock = 1;

    public static readonly Vector2 NoRequest = new(float.NaN, float.NaN);

    public static bool IsNone(Vector2 v) => float.IsNaN(v.X) || float.IsNaN(v.Y);

    // Ops
    public const byte OpEnd = 0x00;
    public const byte OpText = 0x01;
    public const byte OpTextColored = 0x02;
    public const byte OpTextWrapped = 0x03;
    public const byte OpTextDisabled = 0x04;
    public const byte OpBulletText = 0x05;
    public const byte OpSeparatorText = 0x06;
    public const byte OpLabelText = 0x07;
    public const byte OpSeparator = 0x10;
    public const byte OpSameLine = 0x11;
    public const byte OpNewLine = 0x12;
    public const byte OpSpacing = 0x13;
    public const byte OpDummy = 0x14;
    public const byte OpIndent = 0x15;
    public const byte OpUnindent = 0x16;
    public const byte OpButton = 0x20;
    public const byte OpCheckbox = 0x21;
    public const byte OpSliderInt = 0x22;
    public const byte OpSliderFloat = 0x23;
    public const byte OpInputText = 0x24;
    public const byte OpCombo = 0x25;
    public const byte OpSelectable = 0x26;
    public const byte OpProgressBar = 0x27;
    public const byte OpImage = 0x28;          // op level 2
    public const byte OpImageButton = 0x29;
    public const byte OpInputInt = 0x2A;
    public const byte OpInputFloat = 0x2B;
    public const byte OpDragInt = 0x2C;
    public const byte OpDragFloat = 0x2D;

    // Image / ImageButton icon kinds (the engine's ScriptIconKind)
    public const byte IconKindIcon = 0;
    public const byte IconKindObject = 1;
    public const byte IconKindSpell = 2;
    public const byte OpPushID = 0x30;
    public const byte OpPopID = 0x31;
    public const byte OpPushStyleColor = 0x32;
    public const byte OpPopStyleColor = 0x33;
    public const byte OpSetItemTooltip = 0x38;
    public const byte OpChild = 0x40;
    public const byte OpCollapsingHeader = 0x41;
    public const byte OpTreeNode = 0x42;
    // Op level 3 (2026-11-25): Docs/RYNTHLUA_WINDOWS_DESIGN.md §10; the engine's parser has the payloads.
    public const byte OpRadioButton = 0x2E;
    public const byte OpPlot = 0x2F;
    public const byte OpPushStyleVar = 0x34;
    public const byte OpPopStyleVar = 0x35;
    public const byte OpPushFont = 0x36;
    public const byte OpPopFont = 0x37;
    public const byte OpSetNextItemWidth = 0x39;
    public const byte OpDisabled = 0x43;
    public const byte OpCanvas = 0x44;
    public const byte OpTable = 0x50;
    public const byte OpTableSetupColumn = 0x51;
    public const byte OpTableHeadersRow = 0x52;
    public const byte OpTableNextRow = 0x53;
    public const byte OpTableNextColumn = 0x54;
    public const byte OpTableSetColumnIndex = 0x55;
    public const byte OpTabBar = 0x56;
    public const byte OpTabItem = 0x57;
    public const byte OpCanvasShape = 0x58;
    public const byte OpCanvasText = 0x59;
    public const int MaxTableColumns = 32;
    public const int MaxPlotValues = 512;
    // Op level 4 (2026-11-26): Docs/RYNTHLUA_WINDOWS_DESIGN.md §11.
    public const byte OpItemTooltip = 0x45;
    public const byte OpPopup = 0x46;
    public const byte OpCombo2 = 0x49;
    public const byte OpMenu = 0x4A;
    public const byte OpMenuItem = 0x4B;
    /// <summary>Popup kinds (the engine's PopupKind).</summary>
    public const byte PopupContextItem = 0, PopupContextWindow = 1, PopupPlain = 2, PopupModal = 3;
    /// <summary>A label in the 3D world: only in the world list (FlagWorld).</summary>
    public const byte OpWorldLabel = 0x60;
    /// <summary>WorldLabel flags (the engine's ScriptWorldLabels): a dark plate; a place at the player's height.</summary>
    public const byte WorldLabelBackground = 1, WorldLabelNoZ = 2;
    /// <summary>Op header flags (op level 4): report the item's state; the script knows it as hovered.</summary>
    public const byte OpWantsItem = 2, OpKnownHovered = 4;
    /// <summary>Item event flags (the engine's ScriptItemFlags).</summary>
    public const byte ItemHovered = 1, ItemLeft = 2, ItemRight = 4, ItemMiddle = 8, ItemDouble = 16;
    // Op level 5 (2026-11-26): Docs/RYNTHLUA_WINDOWS_DESIGN.md §12.
    public const byte OpInvisibleButton = 0x3A;
    public const byte OpItemOverlay = 0x47;
    public const byte OpDragSource = 0x48;
    public const byte OpDragPayload = 0x4C;
    public const byte OpDropTarget = 0x4D;
    public const byte OpDropAccept = 0x4E;
    public const byte OpAnimate = 0x4F;
    public const byte OpCanvasImage = 0x5A;
    public const byte OpCanvasGroup = 0x5B;
    /// <summary>CanvasShape kinds (the engine's CanvasShapeKind): level 3's 0..5, level 5's 6..9.</summary>
    public const byte ShapeRect = 1, ShapeRectFilled = 2, ShapeRectGradient = 6, ShapePolyline = 7, ShapeConvexFilled = 8, ShapeArc = 9;
    /// <summary>Animation kinds (the engine's AnimKind) and the blend-once flag.</summary>
    public const byte AnimPulse = 0, AnimLift = 1, AnimFadeIn = 2, AnimSpin = 3, AnimProgress = 4, AnimBlend = 5, AnimBlendOnce = 1;
    public const ushort AnimNoStyleColor = 0xFFFF;
    /// <summary>The engine's level-5 limits (DisplayListParser).</summary>
    public const int MaxCanvasPoints = 2048, MaxShapePoints = 64, MaxGroupDepth = 8, MaxAnimations = 64, MaxAnimsPerOp = 4;
    public const int MaxDragType = 32, MaxDragData = 256, MaxAcceptTypes = 8;
    public const float MaxOverlayPad = 64f;
    /// <summary>UiGetInfo Flags bit3: the engine's script window motion is off (engine.json "ScriptWindowMotion": false).</summary>
    public const uint InfoMotionOff = 8;

    // Window flags
    public const uint FlagVisible = 1u << 0;
    public const uint FlagShowInBar = 1u << 1;
    public const uint FlagChromeNone = 1u << 2;
    public const uint FlagClickThrough = 1u << 3;
    public const uint FlagNoBackground = 1u << 4;
    public const uint FlagNoScrollbar = 1u << 5;
    public const uint FlagNoScrollWithMouse = 1u << 6;
    public const uint FlagNoPopOut = 1u << 8;
    public const uint FlagHasError = 1u << 9;
    public const uint FlagPosIsDefault = 1u << 10;
    /// <summary>Op level 4: not a window but the world list (labels in the 3D world); one per submit at most.</summary>
    public const uint FlagWorld = 1u << 12;

    // Event types
    public const ushort EvClicked = 1;
    public const ushort EvBool = 2;
    public const ushort EvInt = 3;
    public const ushort EvFloat = 4;
    public const ushort EvText = 5;
    public const ushort EvOpen = 6;
    public const ushort EvGeometry = 7;
    public const ushort EvVisibility = 8;
    public const ushort EvError = 10;
    public const ushort EvItem = 11;   // op level 4
    public const ushort EvCanvas = 12;
    public const ushort EvDrop = 13;        // op level 5
    public const ushort EvDragState = 14;
    /// <summary>A canvas's reports (the engine's): its clicks; where the mouse is over it.</summary>
    public const byte CanvasClicks = 1, CanvasHover = 2;
    /// <summary>A Canvas event's button for a hover report (not a click).</summary>
    public const byte CanvasHoverOnly = 255;

    // Geometry event flags
    public const uint GeoFocused = 1u << 0;
    public const uint GeoHovered = 1u << 2;

    public static uint Fnv1a(ReadOnlySpan<byte> bytes, uint hash = 2166136261)
    {
        foreach (byte b in bytes)
        {
            hash ^= b;
            hash *= 16777619;
        }
        return hash;
    }

    /// <summary>
    /// The characters of <paramref name="s"/> that can make up its first <paramref name="maxBytes"/>
    /// UTF-8 bytes: every character is at least one byte, so no more than maxBytes of them. Encoding
    /// this prefix and cutting it (CutUtf8) gives the same bytes as encoding the whole string and
    /// cutting that (a surrogate pair split at the prefix's end falls past the cut either way).
    /// </summary>
    public static ReadOnlySpan<char> Prefix(string s, int maxBytes) =>
        s.Length > maxBytes ? s.AsSpan(0, Math.Max(0, maxBytes)) : s.AsSpan();

    /// <summary>The length of <paramref name="s"/> cut to at most <paramref name="max"/> bytes without splitting a character.</summary>
    public static int CutUtf8(ReadOnlySpan<byte> s, int max)
    {
        if (s.Length <= max) return s.Length;
        int n = Math.Max(0, max);
        while (n > 0 && (s[n] & 0xC0) == 0x80) n--;
        return n;
    }

    /// <summary>Bytes one window header can take besides its body (key, title, error text at their limits).</summary>
    private const int MaxWindowHeader = (1 + MaxStr8) * 2 + 4 + 32 + 2 + MaxErrorText + 4 + 4;

    /// <summary>The engine's limit for one whole submit (UiGetInfo MaxBytesPerSubmit, §6.1).</summary>
    public const int DefaultMaxSubmitBytes = 256 * 1024;

    /// <summary>
    /// A submit: the header, then the first <paramref name="count"/> huds (the complete set;
    /// a hud left out closes). Bodies go for huds with BodyDirty while they fit in
    /// <paramref name="maxTotal"/> next to every window's header (at its largest), taken from
    /// <paramref name="start"/> on, round-robin; the rest are sent as "unchanged" and go in a
    /// later submit. Each hud's <see cref="ScriptHud.BodyInSubmit"/> says whether its body went.
    /// The engine refuses a submit over its limit whole, so several large huds changing in the
    /// same tick would otherwise freeze every window. Returns the length written into
    /// <paramref name="buffer"/> (grown as needed).
    /// </summary>
    public static int WriteSubmit(ref byte[] buffer, IReadOnlyList<ScriptHud> huds, int count, uint ackSeq,
        int maxTotal = DefaultMaxSubmitBytes, int start = 0, WorldListBody? world = null)
    {
        int windows = count + (world != null ? 1 : 0);
        long budget = (long)maxTotal - 16 - (long)windows * MaxWindowHeader;
        // The world list first (small, and labels shouldn't wait behind a busy hud).
        if (world != null)
        {
            world.InSubmit = world.Dirty && world.Length <= budget;
            if (world.InSubmit) budget -= world.Length;
        }
        int first = count > 0 ? (int)((uint)start % (uint)count) : 0;
        for (int k = 0; k < count; k++)
        {
            ScriptHud h = huds[(first + k) % count];
            h.BodyInSubmit = h.BodyDirty && h.BodyLength <= budget;
            if (h.BodyInSubmit) budget -= h.BodyLength;
        }

        int size = 16;
        for (int i = 0; i < count; i++)
            size += MaxWindowHeader + (huds[i].BodyInSubmit ? huds[i].BodyLength : 0);
        if (world != null) size += MaxWindowHeader + (world.InSubmit ? world.Length : 0);
        if (buffer.Length < size) buffer = new byte[Math.Max(size, buffer.Length * 2)];
        Span<byte> b = buffer;

        BinaryPrimitives.WriteUInt32LittleEndian(b, Magic);
        BinaryPrimitives.WriteUInt16LittleEndian(b[4..], FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(b[6..], (ushort)windows);
        BinaryPrimitives.WriteUInt32LittleEndian(b[8..], ackSeq);
        int pos = 16;
        for (int i = 0; i < count; i++)
        {
            ScriptHud h = huds[i];
            uint flags = h.HeaderFlags();
            pos = Str8(b, pos, h.KeyUtf8);
            pos = Str8Text(b, pos, h.Title);
            BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], flags); pos += 4;
            pos = Size(b, pos, h.DefaultSize);
            pos = Size(b, pos, h.MinSize);
            pos = Request(b, pos, h.RequestSize);
            pos = Request(b, pos, h.RequestPos);
            if ((flags & FlagHasError) != 0) pos = ErrorText(b, pos, h.LastError);
            BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], h.ListSeq); pos += 4;
            if (h.BodyInSubmit)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], (uint)h.BodyLength); pos += 4;
                h.Body.AsSpan(0, h.BodyLength).CopyTo(b[pos..]);
                pos += h.BodyLength;
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], BodyUnchanged); pos += 4;
            }
        }
        if (world != null)
        {
            // Op level 4: the world list, a window with FlagWorld only (never shown as one: not Visible,
            // not in the bar), no title, no sizes.
            pos = Str8(b, pos, WorldListBody.KeyUtf8);
            pos = Str8(b, pos, ReadOnlySpan<byte>.Empty);
            BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], FlagWorld); pos += 4;
            pos = Size(b, pos, Vector2.Zero);
            pos = Size(b, pos, Vector2.Zero);
            pos = Request(b, pos, NoRequest);
            pos = Request(b, pos, NoRequest);
            BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], world.ListSeq); pos += 4;
            if (world.InSubmit)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], (uint)world.Length); pos += 4;
                world.Body.AsSpan(0, world.Length).CopyTo(b[pos..]);
                pos += world.Length;
            }
            else
            {
                BinaryPrimitives.WriteUInt32LittleEndian(b[pos..], BodyUnchanged); pos += 4;
            }
        }
        BinaryPrimitives.WriteUInt32LittleEndian(b[12..], (uint)pos);
        return pos;
    }

    /// <summary>ErrorText: u16 length + UTF-8 cut to 1 KB, encoding only the part that can be sent (an error can quote a huge string).</summary>
    private static int ErrorText(Span<byte> b, int pos, string? error)
    {
        Span<byte> err = stackalloc byte[3 * (MaxErrorText + 1)];
        int e = Encoding.UTF8.GetBytes(Prefix(error ?? string.Empty, MaxErrorText), err);
        int n = CutUtf8(err[..e], MaxErrorText);
        BinaryPrimitives.WriteUInt16LittleEndian(b[pos..], (ushort)n);
        err[..n].CopyTo(b[(pos + 2)..]);
        return pos + 2 + n;
    }

    /// <summary>A str8 of text, encoding only the part that can be sent (the title can be any length).</summary>
    private static int Str8Text(Span<byte> b, int pos, string s)
    {
        Span<byte> tmp = stackalloc byte[3 * (MaxStr8 + 1)];
        int n = Encoding.UTF8.GetBytes(Prefix(s ?? string.Empty, MaxStr8), tmp);
        return Str8(b, pos, tmp[..n]);
    }

    private static int Str8(Span<byte> b, int pos, ReadOnlySpan<byte> s)
    {
        int n = CutUtf8(s, MaxStr8);
        b[pos] = (byte)n;
        s[..n].CopyTo(b[(pos + 1)..]);
        return pos + 1 + n;
    }

    /// <summary>A size the engine requires finite: anything else is sent as 0 (= engine default).</summary>
    private static int Size(Span<byte> b, int pos, Vector2 v)
    {
        pos = F32(b, pos, float.IsFinite(v.X) ? v.X : 0f);
        return F32(b, pos, float.IsFinite(v.Y) ? v.Y : 0f);
    }

    /// <summary>A request: both NaN = none; a non-finite component makes it none.</summary>
    private static int Request(Span<byte> b, int pos, Vector2 v)
    {
        bool none = !float.IsFinite(v.X) || !float.IsFinite(v.Y);
        pos = F32(b, pos, none ? float.NaN : v.X);
        return F32(b, pos, none ? float.NaN : v.Y);
    }

    private static int F32(Span<byte> b, int pos, float v)
    {
        BinaryPrimitives.WriteSingleLittleEndian(b[pos..], v);
        return pos + 4;
    }
}

/// <summary>
/// Records one hud's render pass into its scratch buffer: one op per ImGui call, in display-list
/// format 1. Keeps the ID stack and the block stack (Child, TreeNode) the way the engine's parser
/// scopes them, so mismatches fail at record time with a message the script author understands.
///
/// Widget keys: FNV-1a(stackHash, the label's ID part: the whole label, or from "###" on).
/// stackHash starts at the hud's hash; PushID(s) hashes the string's bytes into it, PushID(n) its
/// 4 little-endian bytes; an open TreeNode and a Child make their own key the stackHash for their
/// children. CollapsingHeader pushes nothing (as in ImGui).
/// </summary>
internal sealed class HudRecorder
{
    public const int MaxDepth = 32;

    public ScriptHud? Hud;
    public int MaxOps = 1500;
    public int MaxBytes = 64 * 1024;

    private enum BlockKind : byte { Root, Child, Tree, Table, TabBar, TabItem, Disabled, Canvas, Tooltip, Popup, Combo, Menu, Overlay, Group, DragSource, DropTarget }

    private struct Frame
    {
        public BlockKind Kind;
        /// <summary>The stackHash to restore when the block closes.</summary>
        public uint SavedHash;
        /// <summary>Where the block's u32 BlockLength sits in the scratch buffer.</summary>
        public int LengthAt;
        /// <summary>PushIDs and PushStyleColors open in this scope.</summary>
        public int Ids, Colors;
        /// <summary>PushStyleVars and PushFonts open in this scope (op level 3).</summary>
        public int Vars, Fonts;
        /// <summary>A table: its key, its columns, the TableSetupColumns so far, and whether a row or cell has begun.</summary>
        public uint Key;
        public int Columns, Setups;
        public bool Cell;
        /// <summary>A tab bar: its items so far (the first is selected by default).</summary>
        public int Items;
        /// <summary>The last item when the block opened: a tooltip or popup gives it back when it closes, as ImGui does.</summary>
        public int SavedItemAt;
        public uint SavedItemKey;
        /// <summary>A popup: where its close request (u16) sits in the scratch buffer (CloseCurrentPopup patches it).</summary>
        public int CloseAt;
    }

    private readonly Frame[] _frames = new Frame[MaxDepth + 1];   // [0] = the root scope
    private int _frameCount;
    private readonly uint[] _idSaved = new uint[MaxDepth + 1];    // stackHash before each open PushID
    private int _idCount;
    private uint _stackHash;
    /// <summary>Scopes this pass left open that the recorder closed (IDs and colours inside closed blocks).</summary>
    private int _autoClosed;
    private byte[] _tmp = new byte[256];
    /// <summary>
    /// Op level 4: ImGui's "last item" as the replay will have it: where its op header sits (-1 none) and
    /// its key (0: an item without one, such as text). IsItemHovered / IsItemClicked mark that op.
    /// </summary>
    private int _lastItemAt = -1;
    private uint _lastItemKey;
    private byte _curCode;
    /// <summary>
    /// Op level 5: Animate ops waiting for their target (written just before the next op that can take
    /// them, wherever it is; dropped when a block or the pass ends first), and this pass's budgets.
    /// </summary>
    private readonly byte[] _anim = new byte[HudFormat.MaxAnimsPerOp * AnimOpSize];
    private int _animCount;
    private int _animsThisPass, _pointsThisPass;
    private const int AnimOpSize = 4 + 28;

    public void Begin(ScriptHud hud, int maxOps, int maxBytes)
    {
        Hud = hud;
        MaxOps = maxOps;
        MaxBytes = maxBytes;
        hud.ScratchLength = 0;
        hud.OpCount = 0;
        hud.SeenKeys.Clear();
        _frames[0] = new Frame { Kind = BlockKind.Root };
        _frameCount = 1;
        _idCount = 0;
        _autoClosed = 0;
        _stackHash = hud.Hash;
        _lastItemAt = -1;
        _lastItemKey = 0;
        _animCount = 0;
        _animsThisPass = 0;
        _pointsThisPass = 0;
    }

    /// <summary>
    /// Ends the pass: closes the blocks, IDs and colours still open (one console warning per hud),
    /// then writes the End op. Returns the hud.
    /// </summary>
    public ScriptHud End()
    {
        ScriptHud hud = Hud!;
        DropPendingAnims();
        int left = _autoClosed;
        while (_frameCount > 1) left += CloseTop() + 1;
        left += _frames[0].Ids + _frames[0].Colors + _frames[0].Vars + _frames[0].Fonts;   // the engine pops the root's leftovers itself
        _idCount = 0;
        if (left > 0 && !hud.ScopeWarned)
        {
            hud.ScopeWarned = true;
            hud.Ctx.Host.Print($"hud {hud.Name} left {left} ImGui scope(s) open; they were closed");
        }
        Ensure(hud, 4);
        hud.Scratch[hud.ScratchLength++] = HudFormat.OpEnd;
        hud.Scratch[hud.ScratchLength++] = 0;
        hud.Scratch[hud.ScratchLength++] = 0;
        hud.Scratch[hud.ScratchLength++] = 0;
        Hud = null;
        return hud;
    }

    public void Abort()
    {
        Hud = null;
        _frameCount = 1;
        _idCount = 0;
        _animCount = 0;
    }

    /// <summary>Open blocks plus open PushIDs (the engine's nesting depth).</summary>
    public int Depth => _frameCount - 1 + _idCount;

    // ── Keys ────────────────────────────────────────────────────────────

    /// <summary>The widget key <paramref name="label"/> gets under the current ID stack. Writes nothing.</summary>
    public uint KeyOf(string label)
    {
        ReadOnlySpan<byte> bytes = Encode(label ?? string.Empty);
        int hashes = bytes.IndexOf("###"u8);
        return HudFormat.Fnv1a(hashes >= 0 ? bytes[hashes..] : bytes, _stackHash);
    }

    /// <summary>UTF-8 of <paramref name="s"/>, cut to 4 KB on a character boundary, in a reused buffer.</summary>
    private ReadOnlySpan<byte> Encode(string s)
    {
        // Only the first 4096 characters can reach the first 4096 bytes: a huge label costs
        // nothing more, and the buffer stays at most ~12 KB.
        ReadOnlySpan<char> src = HudFormat.Prefix(s, HudFormat.MaxString);
        int max = Encoding.UTF8.GetMaxByteCount(src.Length);
        if (max > _tmp.Length) _tmp = new byte[Math.Max(max, _tmp.Length * 2)];
        int n = Encoding.UTF8.GetBytes(src, _tmp);
        return _tmp.AsSpan(0, HudFormat.CutUtf8(_tmp.AsSpan(0, n), HudFormat.MaxString));
    }

    private static void NoteKey(ScriptHud hud, uint key, string label)
    {
        if (hud.SeenKeys.Add(key) || hud.DuplicateWarned) return;
        hud.DuplicateWarned = true;
        hud.Ctx.Host.Print($"two widgets share the ID '{label}' in hud {hud.Name}; add ##something to one label, or use PushID");
    }

    // ── Text ────────────────────────────────────────────────────────────

    /// <summary>Text, TextWrapped, TextDisabled, BulletText or SeparatorText (by op code).</summary>
    public void Text(byte code, string text)
    {
        if (code is not (HudFormat.OpText or HudFormat.OpTextWrapped or HudFormat.OpTextDisabled
            or HudFormat.OpBulletText or HudFormat.OpSeparatorText))
            code = HudFormat.OpText;
        int payload = BeginOp(code);
        Str(text);
        EndOp(payload);
    }

    public void TextColored(uint abgr, string text)
    {
        int payload = BeginOp(HudFormat.OpTextColored);
        U32(abgr);
        Str(text);
        EndOp(payload);
    }

    public void LabelText(string label, string text)
    {
        int payload = BeginOp(HudFormat.OpLabelText);
        Str(label);
        Str(text);
        EndOp(payload);
    }

    // ── Layout ──────────────────────────────────────────────────────────

    public void Separator() => EndOp(BeginOp(HudFormat.OpSeparator));

    public void SameLine(float offset, float spacing)
    {
        int payload = BeginOp(HudFormat.OpSameLine);
        F32(offset);
        F32(spacing);
        EndOp(payload);
    }

    public void NewLine() => EndOp(BeginOp(HudFormat.OpNewLine));

    public void Spacing() => EndOp(BeginOp(HudFormat.OpSpacing));

    public void Dummy(float w, float h)
    {
        int payload = BeginOp(HudFormat.OpDummy);
        F32(w);
        F32(h);
        EndOp(payload);
    }

    public void Indent(float w)
    {
        int payload = BeginOp(HudFormat.OpIndent);
        F32(w);
        EndOp(payload);
    }

    public void Unindent(float w)
    {
        int payload = BeginOp(HudFormat.OpUnindent);
        F32(w);
        EndOp(payload);
    }

    // ── Widgets ─────────────────────────────────────────────────────────

    public void Button(uint key, string label, float w, float h, bool small)
    {
        int payload = BeginOp(HudFormat.OpButton);
        Keyed(key, label);
        F32(w);
        F32(h);
        U8(small ? (byte)1 : (byte)0);
        EndOp(payload);
    }

    public void Checkbox(uint key, string label, bool value)
    {
        int payload = BeginOp(HudFormat.OpCheckbox);
        Keyed(key, label);
        U8(value ? (byte)1 : (byte)0);
        EndOp(payload);
    }

    public void SliderInt(uint key, string label, int v, int min, int max, string fmt)
    {
        int payload = BeginOp(HudFormat.OpSliderInt);
        Keyed(key, label);
        I32(v);
        I32(min);
        I32(max);
        Str(fmt ?? string.Empty);
        EndOp(payload);
    }

    public void SliderFloat(uint key, string label, float v, float min, float max, string fmt)
    {
        int payload = BeginOp(HudFormat.OpSliderFloat);
        Keyed(key, label);
        F32(v);
        F32(min);
        F32(max);
        Str(fmt ?? string.Empty);
        EndOp(payload);
    }

    /// <summary><paramref name="maxLen"/> (bytes of text) is clamped to 1..4096; the value is cut to it.</summary>
    public void InputText(uint key, string label, string value, int maxLen, uint flags)
    {
        maxLen = Math.Clamp(maxLen, 1, HudFormat.MaxString);
        int payload = BeginOp(HudFormat.OpInputText);
        Keyed(key, label);
        Str(value ?? string.Empty, maxLen);
        U16((ushort)maxLen);
        U32(flags);
        EndOp(payload);
    }

    /// <summary>At most 512 items are written (the engine's limit); an empty list is an empty combo.</summary>
    public void Combo(uint key, string label, int index, IReadOnlyList<string> items)
    {
        int count = Math.Min(items?.Count ?? 0, HudFormat.MaxComboItems);
        int payload = BeginOp(HudFormat.OpCombo);
        Keyed(key, label);
        I32(index);
        U16((ushort)count);
        for (int i = 0; i < count; i++) Str(items![i] ?? string.Empty);
        EndOp(payload);
    }

    public void Selectable(uint key, string label, bool selected, uint flags, float w, float h)
    {
        int payload = BeginOp(HudFormat.OpSelectable);
        Keyed(key, label);
        U8(selected ? (byte)1 : (byte)0);
        U32(flags);
        F32(w);
        F32(h);
        EndOp(payload);
    }

    /// <summary>An empty overlay shows ImGui's percentage.</summary>
    public void ProgressBar(float fraction, float w, float h, string overlay)
    {
        int payload = BeginOp(HudFormat.OpProgressBar);
        F32(fraction);
        F32(w);
        F32(h);
        Str(overlay ?? string.Empty);
        EndOp(payload);
    }

    // ── Icons and number inputs (op level 2) ────────────────────────────

    /// <summary>An AC icon: kind (icon / object / spell) and id, size, uv0, uv1, tint and border (0xAABBGGRR).</summary>
    public void Image(byte kind, uint id, float w, float h, Vector2 uv0, Vector2 uv1, uint tint, uint border)
    {
        int payload = BeginOp(HudFormat.OpImage);
        IconBody(kind, id, w, h, uv0, uv1, tint, border);
        EndOp(payload);
    }

    /// <summary>A button showing an AC icon; <paramref name="strId"/> is its ID (not drawn). bg and tint are 0xAABBGGRR.</summary>
    public void ImageButton(uint key, string strId, byte kind, uint id, float w, float h, Vector2 uv0, Vector2 uv1, uint bg, uint tint)
    {
        int payload = BeginOp(HudFormat.OpImageButton);
        Keyed(key, strId);
        IconBody(kind, id, w, h, uv0, uv1, bg, tint);
        EndOp(payload);
    }

    private void IconBody(byte kind, uint id, float w, float h, Vector2 uv0, Vector2 uv1, uint col1, uint col2)
    {
        U8(kind);
        U32(id);
        F32(w);
        F32(h);
        F32(uv0.X);
        F32(uv0.Y);
        F32(uv1.X);
        F32(uv1.Y);
        U32(col1);
        U32(col2);
    }

    public void InputInt(uint key, string label, int v, int step, int stepFast, uint flags)
    {
        int payload = BeginOp(HudFormat.OpInputInt);
        Keyed(key, label);
        I32(v);
        I32(step);
        I32(stepFast);
        U32(flags);
        EndOp(payload);
    }

    public void InputFloat(uint key, string label, float v, float step, float stepFast, string fmt, uint flags)
    {
        int payload = BeginOp(HudFormat.OpInputFloat);
        Keyed(key, label);
        F32(v);
        F32(step);
        F32(stepFast);
        Str(fmt ?? string.Empty);
        U32(flags);
        EndOp(payload);
    }

    public void DragInt(uint key, string label, int v, float speed, int min, int max, string fmt, uint flags)
    {
        int payload = BeginOp(HudFormat.OpDragInt);
        Keyed(key, label);
        I32(v);
        F32(speed);
        I32(min);
        I32(max);
        Str(fmt ?? string.Empty);
        U32(flags);
        EndOp(payload);
    }

    public void DragFloat(uint key, string label, float v, float speed, float min, float max, string fmt, uint flags)
    {
        int payload = BeginOp(HudFormat.OpDragFloat);
        Keyed(key, label);
        F32(v);
        F32(speed);
        F32(min);
        F32(max);
        Str(fmt ?? string.Empty);
        U32(flags);
        EndOp(payload);
    }

    public void SetItemTooltip(string text)
    {
        int payload = BeginOp(HudFormat.OpSetItemTooltip);
        Str(text);
        EndOp(payload);
    }

    // ── IDs and style ───────────────────────────────────────────────────

    public void PushID(string s)
    {
        CheckDepth();
        ScriptHud hud = Hud!;
        int payload = BeginOp(HudFormat.OpPushID);
        U8(0);
        int strAt = hud.ScratchLength + 2;
        Str(s ?? string.Empty);
        uint hash = HudFormat.Fnv1a(hud.Scratch.AsSpan(strAt, hud.ScratchLength - strAt), _stackHash);
        EndOp(payload);
        OpenId(hash);
    }

    public void PushID(int n)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpPushID);
        U8(1);
        I32(n);
        EndOp(payload);
        Span<byte> le = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(le, n);
        OpenId(HudFormat.Fnv1a(le, _stackHash));
    }

    private void OpenId(uint hash)
    {
        _idSaved[_idCount++] = _stackHash;
        _stackHash = hash;
        _frames[_frameCount - 1].Ids++;
    }

    public void PopID()
    {
        ref Frame top = ref _frames[_frameCount - 1];
        if (top.Ids == 0) throw new ScriptRuntimeException("ImGui.PopID() without a PushID() in this block");
        EndOp(BeginOp(HudFormat.OpPopID));
        top.Ids--;
        _stackHash = _idSaved[--_idCount];
    }

    public void PushStyleColor(int colId, uint abgr)
    {
        int payload = BeginOp(HudFormat.OpPushStyleColor);
        U16((ushort)Math.Clamp(colId, 0, ushort.MaxValue));
        U32(abgr);
        EndOp(payload);
        _frames[_frameCount - 1].Colors++;
    }

    public void PopStyleColor(int count)
    {
        if (count <= 0) return;
        ref Frame top = ref _frames[_frameCount - 1];
        if (count > top.Colors)
            throw new ScriptRuntimeException($"ImGui.PopStyleColor({count}) pops more than were pushed ({top.Colors} in this block)");
        for (int left = count; left > 0; left -= 255)
        {
            int payload = BeginOp(HudFormat.OpPopStyleColor);
            U8((byte)Math.Min(left, 255));
            EndOp(payload);
        }
        top.Colors -= count;
    }

    // ── Blocks ──────────────────────────────────────────────────────────

    public void BeginChild(uint key, string id, float w, float h, bool border, uint windowFlags)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpChild, HudFormat.OpHasBlock);
        Keyed(key, id);
        F32(w);
        F32(h);
        U8(border ? (byte)1 : (byte)0);
        U32(windowFlags);
        EndOp(payload);
        OpenBlock(BlockKind.Child, key);
    }

    public void EndChild() => CloseKind(BlockKind.Child, "EndChild", "without a matching BeginChild()");

    /// <summary>A plain op (ImGui has no end call for it): its contents follow it as ordinary ops.</summary>
    public void CollapsingHeader(uint key, string label, uint flags, bool recordedOpen)
    {
        int payload = BeginOp(HudFormat.OpCollapsingHeader);
        Keyed(key, label);
        U32(flags);
        U8(recordedOpen ? (byte)1 : (byte)0);
        EndOp(payload);
    }

    /// <summary>
    /// Recorded open: the block stays open until <see cref="TreePop"/>. Recorded closed: an empty
    /// block, closed at once (the script doesn't call TreePop for a closed node).
    /// </summary>
    public void TreeNode(uint key, string label, uint flags, bool recordedOpen)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpTreeNode, HudFormat.OpHasBlock);
        Keyed(key, label);
        U32(flags);
        U8(recordedOpen ? (byte)1 : (byte)0);
        EndOp(payload);
        if (recordedOpen) OpenBlock(BlockKind.Tree, key);
        else
        {
            U32(0);   // BlockLength 0: no children
            CheckBytes();
        }
    }

    public void TreePop() => CloseKind(BlockKind.Tree, "TreePop", "without an open TreeNode");

    private void OpenBlock(BlockKind kind, uint key)
    {
        ScriptHud hud = Hud!;
        int lengthAt = hud.ScratchLength;
        U32(0);   // BlockLength, patched by CloseTop
        CheckBytes();   // before the frame opens, so a throw leaves nothing half-open
        _frames[_frameCount++] = new Frame
        {
            Kind = kind, SavedHash = _stackHash, LengthAt = lengthAt, Key = key,
            SavedItemAt = _lastItemAt, SavedItemKey = _lastItemKey,
        };
        _stackHash = key;
    }

    /// <summary>Closes the innermost block: patches its length, drops its IDs. Returns the IDs and colours it left open.</summary>
    private int CloseTop()
    {
        ScriptHud hud = Hud!;
        DropPendingAnims();   // an animation inside a block applies to something in it
        Frame f = _frames[--_frameCount];
        _idCount -= f.Ids;
        _stackHash = f.SavedHash;
        int length = hud.ScratchLength - (f.LengthAt + 4);
        BinaryPrimitives.WriteUInt32LittleEndian(hud.Scratch.AsSpan(f.LengthAt), (uint)length);
        // ImGui's last item after the block: a tooltip or popup gives back the one before it (ImGui's
        // End() restores it); a child window or table is an item without a key; a tree, tab or disabled
        // block leaves its own last item.
        switch (f.Kind)
        {
            case BlockKind.Tooltip:
            case BlockKind.Popup:
            case BlockKind.Combo:
            case BlockKind.Menu:
            // Op level 5: an overlay, a group and a drop target only draw or listen; a drag source's
            // preview is ImGui's drag tooltip: each gives back the item before it.
            case BlockKind.Overlay:
            case BlockKind.Group:
            case BlockKind.DragSource:
            case BlockKind.DropTarget:
                // A combo or menu gives back itself (it was the last item when its block opened).
                _lastItemAt = f.SavedItemAt;
                _lastItemKey = f.SavedItemKey;
                break;
            case BlockKind.Child:
            case BlockKind.Table:
            case BlockKind.TabBar:
                _lastItemAt = -1;
                _lastItemKey = 0;
                break;
        }
        return f.Ids + f.Colors + f.Vars + f.Fonts;
    }

    // ── Op level 4 (2026-11-26): tooltips and item state ────────────────

    /// <summary>The ops ImGui counts as an item (its "last item" after them).</summary>
    private static bool IsItemCode(byte code) =>
        code is >= HudFormat.OpText and <= HudFormat.OpLabelText or HudFormat.OpSeparator or HudFormat.OpDummy
        or >= HudFormat.OpButton and <= HudFormat.OpPlot
        or HudFormat.OpCollapsingHeader or HudFormat.OpTreeNode or HudFormat.OpCanvas or HudFormat.OpTabItem
        or HudFormat.OpCombo2 or HudFormat.OpMenu or HudFormat.OpMenuItem or HudFormat.OpInvisibleButton;

    /// <summary>The items whose hover and clicks the engine can report (they have a key): the engine's CanReportItem.</summary>
    private static bool CanReportItem(byte code) =>
        code is >= HudFormat.OpButton and <= HudFormat.OpSelectable or HudFormat.OpImageButton
        or >= HudFormat.OpInputInt and <= HudFormat.OpRadioButton
        or HudFormat.OpCollapsingHeader or HudFormat.OpTreeNode or HudFormat.OpTabItem
        or HudFormat.OpCombo2 or HudFormat.OpMenu or HudFormat.OpMenuItem or HudFormat.OpInvisibleButton;

    /// <summary>What a tooltip may hold, as the engine's AllowedInTooltip: display ops only.</summary>
    private static bool AllowedInTooltip(byte code) =>
        code is >= HudFormat.OpText and <= HudFormat.OpLabelText
        or >= HudFormat.OpSeparator and <= HudFormat.OpUnindent
        or HudFormat.OpProgressBar or HudFormat.OpImage or HudFormat.OpPlot
        or HudFormat.OpPushID or HudFormat.OpPopID or HudFormat.OpPushStyleColor or HudFormat.OpPopStyleColor
        or HudFormat.OpPushStyleVar or HudFormat.OpPopStyleVar or HudFormat.OpPushFont or HudFormat.OpPopFont
        or HudFormat.OpSetNextItemWidth or HudFormat.OpDisabled or HudFormat.OpCanvas
        or HudFormat.OpCanvasShape or HudFormat.OpCanvasText
        or >= HudFormat.OpTable and <= HudFormat.OpTableSetColumnIndex
        or HudFormat.OpItemOverlay or HudFormat.OpCanvasImage or HudFormat.OpCanvasGroup;

    /// <summary>The ops that draw into a canvas, an overlay or a group (the engine's IsCanvasOp).</summary>
    private static bool IsCanvasOp(byte code) =>
        code is HudFormat.OpCanvasShape or HudFormat.OpCanvasText or HudFormat.OpCanvasImage or HudFormat.OpCanvasGroup;

    /// <summary>What an animation can be attached to (the engine's IsAnimTarget).</summary>
    private static bool IsAnimTarget(byte code) =>
        code is >= HudFormat.OpText and <= HudFormat.OpLabelText or >= HudFormat.OpButton and <= HudFormat.OpPlot
        or HudFormat.OpInvisibleButton or HudFormat.OpMenuItem or HudFormat.OpCanvas or HudFormat.OpItemOverlay
        or HudFormat.OpCanvasShape or HudFormat.OpCanvasText or HudFormat.OpCanvasImage or HudFormat.OpCanvasGroup;

    private bool InKind(BlockKind kind)
    {
        for (int i = _frameCount - 1; i > 0; i--)
            if (_frames[i].Kind == kind) return true;
        return false;
    }

    /// <summary>The last item's key (0: none, or an item without a key such as text).</summary>
    public uint LastItemKey => _lastItemAt >= 0 ? _lastItemKey : 0;

    /// <summary>Asks the engine for the last item's hover and clicks; <paramref name="knownHovered"/> is the hover the script has.</summary>
    public void WantLastItem(bool knownHovered)
    {
        if (_lastItemAt < 0 || _lastItemKey == 0) return;
        ScriptHud hud = Hud!;
        byte f = (byte)(hud.Scratch[_lastItemAt + 1] | HudFormat.OpWantsItem);
        f = knownHovered ? (byte)(f | HudFormat.OpKnownHovered) : (byte)(f & ~HudFormat.OpKnownHovered);
        hud.Scratch[_lastItemAt + 1] = f;
    }

    /// <summary>A tooltip: <paramref name="now"/> false = the item before it's (shown while it is hovered), true = shown now.</summary>
    public void BeginTooltip(bool now)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpItemTooltip, HudFormat.OpHasBlock);
        U8(now ? (byte)1 : (byte)0);
        EndOp(payload);
        OpenBlock(BlockKind.Tooltip, _stackHash);
    }

    public void EndTooltip() => CloseKind(BlockKind.Tooltip, "EndTooltip", "without a matching BeginItemTooltip() or BeginTooltip()");

    // ── Op level 4: popups, combos, menus ───────────────────────────────

    /// <summary>
    /// A popup (HudFormat.Popup* kind) and its content, recorded every pass; the engine shows it while
    /// it is open. <paramref name="openRequest"/> / <paramref name="closeRequest"/>: 0 or a number the
    /// engine acts on once (OpenPopup / CloseCurrentPopup).
    /// </summary>
    public void BeginPopup(byte kind, uint key, string id, uint flags, bool recordedOpen, ushort openRequest, ushort closeRequest)
    {
        CheckDepth();
        ScriptHud hud = Hud!;
        int payload = BeginOp(HudFormat.OpPopup, HudFormat.OpHasBlock);
        U8(kind);
        // Not Keyed: a popup often shares its name with the button that opens it ("Options"), which is
        // fine in ImGui; it is still a key this pass drew (its open state is kept).
        U32(key);
        Str(id ?? string.Empty);
        hud.SeenKeys.Add(key);
        U32(flags);
        U8(recordedOpen ? (byte)1 : (byte)0);
        U16(openRequest);
        int closeAt = hud.ScratchLength;
        U16(closeRequest);
        EndOp(payload);
        OpenBlock(BlockKind.Popup, key);
        _frames[_frameCount - 1].CloseAt = closeAt;
    }

    public void EndPopup() => CloseKind(BlockKind.Popup, "EndPopup", "without a matching BeginPopup(), BeginPopupModal() or BeginPopupContext*()");

    /// <summary>The innermost open popup (any depth): its key and where its close request sits. False outside one.</summary>
    public bool CurrentPopup(out uint key, out int closeAt)
    {
        for (int i = _frameCount - 1; i > 0; i--)
            if (_frames[i].Kind == BlockKind.Popup) { key = _frames[i].Key; closeAt = _frames[i].CloseAt; return true; }
        key = 0;
        closeAt = -1;
        return false;
    }

    /// <summary>Writes a close request into an open popup's op (CloseCurrentPopup, after its Begin).</summary>
    public void PatchCloseRequest(int closeAt, ushort request)
    {
        if (closeAt < 0) return;
        BinaryPrimitives.WriteUInt16LittleEndian(Hud!.Scratch.AsSpan(closeAt), request);
    }

    public void BeginCombo(uint key, string label, string preview, uint flags)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpCombo2, HudFormat.OpHasBlock);
        Keyed(key, label);
        Str(preview ?? string.Empty);
        U32(flags);
        EndOp(payload);
        OpenBlock(BlockKind.Combo, key);
    }

    public void EndCombo() => CloseKind(BlockKind.Combo, "EndCombo", "without a matching BeginCombo()");

    /// <summary>A popup, combo or menu encloses the cursor, without a child window in between (where BeginMenu goes).</summary>
    private bool InMenuHost()
    {
        for (int i = _frameCount - 1; i > 0; i--)
        {
            BlockKind k = _frames[i].Kind;
            if (k is BlockKind.Popup or BlockKind.Combo or BlockKind.Menu) return true;
            if (k == BlockKind.Child) return false;
        }
        return false;
    }

    public void BeginMenu(uint key, string label, bool enabled)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpMenu, HudFormat.OpHasBlock);
        Keyed(key, label);
        U8(enabled ? (byte)1 : (byte)0);
        EndOp(payload);
        OpenBlock(BlockKind.Menu, key);
    }

    public void EndMenu() => CloseKind(BlockKind.Menu, "EndMenu", "without a matching BeginMenu()");

    public void MenuItem(uint key, string label, string shortcut, bool selected, bool enabled)
    {
        int payload = BeginOp(HudFormat.OpMenuItem);
        Keyed(key, label);
        Str(shortcut ?? string.Empty);
        U8(selected ? (byte)1 : (byte)0);
        U8(enabled ? (byte)1 : (byte)0);
        EndOp(payload);
    }

    // ── Op level 3 (2026-11-25): tables, tabs, style, fonts, plots, a canvas ──

    /// <summary>
    /// What belongs where, as the engine's parser has it (it drops anything else): a tab bar holds only
    /// its tabs, a canvas only its shapes, a table's row calls only the table itself, and a table
    /// nothing before its first row or cell. Here a mistake is an error the script's author can read.
    /// </summary>
    private void CheckBelongs(byte code)
    {
        ref Frame top = ref _frames[_frameCount - 1];
        bool tableOp = code is HudFormat.OpTableSetupColumn or HudFormat.OpTableHeadersRow or HudFormat.OpTableNextRow
            or HudFormat.OpTableNextColumn or HudFormat.OpTableSetColumnIndex;
        bool canvasOp = IsCanvasOp(code);
        bool canvasScope = top.Kind is BlockKind.Canvas or BlockKind.Overlay or BlockKind.Group;
        if (top.Kind == BlockKind.TabBar && code != HudFormat.OpTabItem)
            throw new ScriptRuntimeException("only BeginTabItem() goes directly inside a BeginTabBar(); put the rest inside a tab");
        if (code == HudFormat.OpTabItem && top.Kind != BlockKind.TabBar)
            throw new ScriptRuntimeException("BeginTabItem() outside a BeginTabBar()");
        if (canvasScope && !canvasOp && code != HudFormat.OpDropTarget)
            throw new ScriptRuntimeException(top.Kind switch
            {
                BlockKind.Overlay => "only the Canvas* calls draw inside a BeginItemOverlay(); call EndItemOverlay() first",
                BlockKind.Group => "only the Canvas* calls draw inside a BeginCanvasGroup(); call EndCanvasGroup() first",
                _ => "only the Canvas* calls draw inside a BeginCanvas(); call EndCanvas() first",
            });
        if (canvasOp && !canvasScope)
            throw new ScriptRuntimeException("the Canvas* calls draw only inside a BeginCanvas() (or, op level 5, a BeginItemOverlay())");
        // Op level 5: a drop target holds its accepts only; a payload goes directly in its source.
        if (top.Kind == BlockKind.DropTarget && code != HudFormat.OpDropAccept)
            throw new ScriptRuntimeException("only AcceptDragDropPayload() goes between BeginDragDropTarget() and EndDragDropTarget()");
        if (code == HudFormat.OpDropAccept && top.Kind != BlockKind.DropTarget)
            throw new ScriptRuntimeException("AcceptDragDropPayload() works only directly between BeginDragDropTarget() and EndDragDropTarget()");
        if (code == HudFormat.OpDragPayload && top.Kind != BlockKind.DragSource)
            throw new ScriptRuntimeException("SetDragDropPayload() works only directly between BeginDragDropSource() and EndDragDropSource()");
        if (code != HudFormat.OpDragPayload && !AllowedInTooltip(code) && InKind(BlockKind.DragSource))
            throw new ScriptRuntimeException("a drag preview only shows things (text, icons, the canvas): no widgets, popups, drag sources or drop targets in it");
        if (tableOp && top.Kind != BlockKind.Table)
            throw new ScriptRuntimeException(_frameCount > 1 && HasOpenTable()
                ? "the Table* calls go directly in the table, not inside a block in one of its cells"
                : "the Table* calls go between BeginTable() and EndTable()");
        if (top.Kind == BlockKind.Table && !tableOp && !top.Cell)
            throw new ScriptRuntimeException("call TableNextRow() or TableNextColumn() before putting anything in a table");
        if (!AllowedInTooltip(code) && InKind(BlockKind.Tooltip))
            throw new ScriptRuntimeException("a tooltip only shows things (text, icons, separators, tables, plots, the canvas); it takes no input, so no widgets, headers, tabs, popups or child windows in it");
        if (code == HudFormat.OpMenu && !InMenuHost())
            throw new ScriptRuntimeException("BeginMenu() goes inside a popup, a combo or another menu (BeginPopup*, BeginCombo, BeginMenu); for a plain list use MenuItem or Selectable");
    }

    private bool HasOpenTable()
    {
        for (int i = _frameCount - 1; i > 0; i--)
            if (_frames[i].Kind == BlockKind.Table) return true;
        return false;
    }

    /// <summary>The innermost open table's key (TableGetSortSpecs, anywhere inside the table).</summary>
    public bool CurrentTable(out uint key)
    {
        for (int i = _frameCount - 1; i > 0; i--)
            if (_frames[i].Kind == BlockKind.Table) { key = _frames[i].Key; return true; }
        key = 0;
        return false;
    }

    /// <summary>A tab bar's next item: is it the bar's first (selected when nothing is known yet)?</summary>
    public bool NextTabIsFirst() => _frames[_frameCount - 1].Kind == BlockKind.TabBar && _frames[_frameCount - 1].Items == 0;

    /// <summary>Closes the innermost block if it is a <paramref name="kind"/>; otherwise says what is in the way.</summary>
    private void CloseKind(BlockKind kind, string endName, string without)
    {
        BlockKind top = _frames[_frameCount - 1].Kind;
        if (top != kind)
            throw new ScriptRuntimeException(top == BlockKind.Root
                ? $"ImGui.{endName}() {without}"
                : $"ImGui.{endName}() inside an open {Opened(top)}; call {Closer(top)}() first");
        _autoClosed += CloseTop();
    }

    private static string Opened(BlockKind k) => k switch
    {
        BlockKind.Child => "BeginChild()",
        BlockKind.Tree => "TreeNode",
        BlockKind.Table => "BeginTable()",
        BlockKind.TabBar => "BeginTabBar()",
        BlockKind.TabItem => "BeginTabItem()",
        BlockKind.Disabled => "BeginDisabled()",
        BlockKind.Canvas => "BeginCanvas()",
        BlockKind.Tooltip => "BeginItemTooltip() / BeginTooltip()",
        BlockKind.Popup => "BeginPopup*()",
        BlockKind.Combo => "BeginCombo()",
        BlockKind.Menu => "BeginMenu()",
        BlockKind.Overlay => "BeginItemOverlay()",
        BlockKind.Group => "BeginCanvasGroup() / CanvasPushClipRect()",
        BlockKind.DragSource => "BeginDragDropSource()",
        BlockKind.DropTarget => "BeginDragDropTarget()",
        _ => "block",
    };

    private static string Closer(BlockKind k) => k switch
    {
        BlockKind.Child => "EndChild",
        BlockKind.Tree => "TreePop",
        BlockKind.Table => "EndTable",
        BlockKind.TabBar => "EndTabBar",
        BlockKind.TabItem => "EndTabItem",
        BlockKind.Disabled => "EndDisabled",
        BlockKind.Canvas => "EndCanvas",
        BlockKind.Tooltip => "EndTooltip",
        BlockKind.Popup => "EndPopup",
        BlockKind.Combo => "EndCombo",
        BlockKind.Menu => "EndMenu",
        BlockKind.Overlay => "EndItemOverlay",
        BlockKind.Group => "EndCanvasGroup (or CanvasPopClipRect)",
        BlockKind.DragSource => "EndDragDropSource",
        BlockKind.DropTarget => "EndDragDropTarget",
        _ => "End",
    };

    public void RadioButton(uint key, string label, bool active)
    {
        int payload = BeginOp(HudFormat.OpRadioButton);
        Keyed(key, label);
        U8(active ? (byte)1 : (byte)0);
        EndOp(payload);
    }

    /// <summary>A plot: lines (histogram false) or a histogram; NaN scale = automatic; the last MaxPlotValues values.</summary>
    public void Plot(bool histogram, string label, IReadOnlyList<float> values, int offset, string overlay, float min, float max, float w, float h)
    {
        int payload = BeginOp(HudFormat.OpPlot);
        U8(histogram ? (byte)1 : (byte)0);
        Str(label ?? string.Empty);
        Str(overlay ?? string.Empty);
        U8((byte)((float.IsFinite(min) ? 0 : 1) | (float.IsFinite(max) ? 0 : 2)));
        F32(min);
        F32(max);
        F32(w);
        F32(h);
        int n = Math.Min(values.Count, HudFormat.MaxPlotValues);
        U16((ushort)n);
        // ImGui's values_offset: the plot starts at that value and wraps (a ring buffer).
        int start = values.Count - n;
        int shift = values.Count > 0 ? ((offset % values.Count) + values.Count) % values.Count : 0;
        for (int i = 0; i < n; i++) F32(values[(start + i + shift) % values.Count]);
        EndOp(payload);
    }

    public void PushStyleVar(int var, float x, float y)
    {
        int payload = BeginOp(HudFormat.OpPushStyleVar);
        U16((ushort)Math.Clamp(var, 0, ushort.MaxValue));
        F32(x);
        F32(y);
        EndOp(payload);
        _frames[_frameCount - 1].Vars++;
    }

    public void PopStyleVar(int count)
    {
        if (count <= 0) return;
        ref Frame top = ref _frames[_frameCount - 1];
        if (count > top.Vars)
            throw new ScriptRuntimeException($"ImGui.PopStyleVar({count}) pops more than were pushed ({top.Vars} in this block)");
        for (int left = count; left > 0; left -= 255)
        {
            int payload = BeginOp(HudFormat.OpPopStyleVar);
            U8((byte)Math.Min(left, 255));
            EndOp(payload);
        }
        top.Vars -= count;
    }

    public void PushFont(byte font)
    {
        int payload = BeginOp(HudFormat.OpPushFont);
        U8(font);
        EndOp(payload);
        _frames[_frameCount - 1].Fonts++;
    }

    public void PopFont()
    {
        ref Frame top = ref _frames[_frameCount - 1];
        if (top.Fonts == 0) throw new ScriptRuntimeException("ImGui.PopFont() without a PushFont() in this block");
        int payload = BeginOp(HudFormat.OpPopFont);
        U8(1);
        EndOp(payload);
        top.Fonts--;
    }

    public void SetNextItemWidth(float w)
    {
        int payload = BeginOp(HudFormat.OpSetNextItemWidth);
        F32(w);
        EndOp(payload);
    }

    public void BeginDisabled(bool disabled)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpDisabled, HudFormat.OpHasBlock);
        U8(disabled ? (byte)1 : (byte)0);
        EndOp(payload);
        OpenBlock(BlockKind.Disabled, _stackHash);
    }

    public void EndDisabled() => CloseKind(BlockKind.Disabled, "EndDisabled", "without a matching BeginDisabled()");

    /// <summary>
    /// A canvas; <paramref name="key"/> nonzero (op level 4): the engine reports its clicks and, with
    /// <paramref name="reports"/> HudFormat.CanvasHover, where the mouse is over it. Without a key the op
    /// is the level-3 one, byte for byte.
    /// </summary>
    public void BeginCanvas(float w, float h, uint key = 0, byte reports = 0, string id = "")
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpCanvas, HudFormat.OpHasBlock);
        F32(w);
        F32(h);
        if (key != 0)
        {
            U32(key);
            U8(reports);
            NoteKey(Hud!, key, id);
        }
        EndOp(payload);
        OpenBlock(BlockKind.Canvas, _stackHash);
    }

    public void EndCanvas() => CloseKind(BlockKind.Canvas, "EndCanvas", "without a matching BeginCanvas()");

    /// <summary>A shape (the engine's CanvasShapeKind): points x0, y0, x1, y1, x2, y2 (a circle: x, y, r), in canvas units.</summary>
    public void CanvasShape(byte shape, uint abgr, float x0, float y0, float x1, float y1, float x2, float y2, float rounding, float thickness)
    {
        int payload = BeginOp(HudFormat.OpCanvasShape);
        U8(shape);
        U32(abgr);
        F32(x0); F32(y0); F32(x1); F32(y1); F32(x2); F32(y2);
        F32(rounding);
        F32(thickness);
        EndOp(payload);
    }

    public void CanvasText(float x, float y, uint abgr, string text)
    {
        int payload = BeginOp(HudFormat.OpCanvasText);
        F32(x);
        F32(y);
        U32(abgr);
        Str(text ?? string.Empty);
        EndOp(payload);
    }

    /// <summary>A table; <paramref name="knownSort"/> is the sort the script knows (-2 none known: the engine reports it).</summary>
    public void BeginTable(uint key, string id, int columns, uint flags, float outerW, float outerH, float innerWidth, int knownSort)
    {
        if (columns < 1 || columns > HudFormat.MaxTableColumns)
            throw new ScriptRuntimeException($"ImGui.BeginTable: {columns} columns (1 to {HudFormat.MaxTableColumns})");
        CheckDepth();
        int payload = BeginOp(HudFormat.OpTable, HudFormat.OpHasBlock);
        Keyed(key, id);
        U8((byte)columns);
        U32(flags);
        F32(outerW);
        F32(outerH);
        F32(innerWidth);
        I32(knownSort);
        EndOp(payload);
        OpenBlock(BlockKind.Table, key);
        _frames[_frameCount - 1].Columns = columns;
    }

    public void EndTable() => CloseKind(BlockKind.Table, "EndTable", "without a matching BeginTable()");

    public void TableSetupColumn(string label, uint flags, float widthOrWeight)
    {
        ref Frame top = ref _frames[_frameCount - 1];
        if (top.Kind == BlockKind.Table)
        {
            if (top.Cell) throw new ScriptRuntimeException("ImGui.TableSetupColumn() after the table's first row: set the columns up first");
            if (top.Setups >= top.Columns)
                throw new ScriptRuntimeException($"ImGui.TableSetupColumn() called more times than the table has columns ({top.Columns})");
        }
        int payload = BeginOp(HudFormat.OpTableSetupColumn);
        Str(label ?? string.Empty);
        U32(flags);
        F32(widthOrWeight);
        EndOp(payload);
        top.Setups++;
    }

    public void TableHeadersRow()
    {
        EndOp(BeginOp(HudFormat.OpTableHeadersRow));
        _frames[_frameCount - 1].Cell = true;
    }

    public void TableNextRow(float minHeight)
    {
        int payload = BeginOp(HudFormat.OpTableNextRow);
        F32(minHeight);
        EndOp(payload);
        _frames[_frameCount - 1].Cell = true;
    }

    public void TableNextColumn()
    {
        EndOp(BeginOp(HudFormat.OpTableNextColumn));
        _frames[_frameCount - 1].Cell = true;
    }

    public void TableSetColumnIndex(int column)
    {
        ref Frame top = ref _frames[_frameCount - 1];
        if (top.Kind == BlockKind.Table && (column < 0 || column >= top.Columns))
            throw new ScriptRuntimeException($"ImGui.TableSetColumnIndex({column}): the table has columns 0 to {top.Columns - 1}");
        if (top.Kind == BlockKind.Table && !top.Cell)
            throw new ScriptRuntimeException("ImGui.TableSetColumnIndex() before the table's first row: call TableNextRow() first");
        int payload = BeginOp(HudFormat.OpTableSetColumnIndex);
        U8((byte)Math.Clamp(column, 0, 255));
        EndOp(payload);
        top.Cell = true;
    }

    public void BeginTabBar(uint key, string id, uint flags)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpTabBar, HudFormat.OpHasBlock);
        Str(id ?? string.Empty);
        U32(flags);
        EndOp(payload);
        OpenBlock(BlockKind.TabBar, key);
    }

    public void EndTabBar() => CloseKind(BlockKind.TabBar, "EndTabBar", "without a matching BeginTabBar()");

    /// <summary>
    /// A tab. Recorded selected: the block stays open until <see cref="EndTabItem"/>. Not selected: an
    /// empty block, closed at once (the script doesn't call EndTabItem for it), as a closed TreeNode.
    /// </summary>
    public void TabItem(uint key, string label, uint flags, bool recordedSelected)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpTabItem, HudFormat.OpHasBlock);
        Keyed(key, label);
        U32(flags);
        U8(recordedSelected ? (byte)1 : (byte)0);
        EndOp(payload);
        _frames[_frameCount - 1].Items++;
        if (recordedSelected) OpenBlock(BlockKind.TabItem, key);
        else
        {
            U32(0);
            CheckBytes();
        }
    }

    public void EndTabItem() => CloseKind(BlockKind.TabItem, "EndTabItem", "without a selected BeginTabItem() (call it only when BeginTabItem returned true)");

    // ── Op level 5 (2026-11-26): drawing like a plugin ──────────────────

    /// <summary>Inside a canvas, an overlay or a group (where the Canvas* calls and region drop targets go).</summary>
    public bool InCanvas => _frames[_frameCount - 1].Kind is BlockKind.Canvas or BlockKind.Overlay or BlockKind.Group;

    public void InvisibleButton(uint key, string id, float w, float h, uint flags)
    {
        int payload = BeginOp(HudFormat.OpInvisibleButton);
        Keyed(key, id);
        F32(w);
        F32(h);
        U32(flags);
        EndOp(payload);
    }

    /// <summary>Canvas shapes on the item before it: <paramref name="anchor"/> 0..8 (row-major from its top-left), layer 0 item / 1 front.</summary>
    public void BeginItemOverlay(byte anchor, byte layer, float pad)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpItemOverlay, HudFormat.OpHasBlock);
        U8(anchor);
        U8(layer);
        F32(pad);
        EndOp(payload);
        OpenBlock(BlockKind.Overlay, _stackHash);
    }

    public void EndItemOverlay() => CloseKind(BlockKind.Overlay, "EndItemOverlay", "without a matching BeginItemOverlay()");

    /// <summary>A rect kind (1 outline, 2 filled, 6 gradient) with ImDrawFlags corners, or a frame rectangle (x0, y0 from the frame's top-left, x1, y1 from its bottom-right).</summary>
    public void CanvasRect5(byte shape, uint abgr, float x0, float y0, float x1, float y1, float rounding, float thickness,
        uint corners, bool frame, uint ur = 0, uint br = 0, uint bl = 0)
    {
        int payload = BeginOp(HudFormat.OpCanvasShape);
        U8(shape);
        U32(abgr);
        F32(x0); F32(y0); F32(x1); F32(y1); F32(0); F32(0);
        F32(rounding);
        F32(thickness);
        if (shape == HudFormat.ShapeRectGradient) { U32(ur); U32(br); U32(bl); }
        U32(corners);
        U8(frame ? (byte)1 : (byte)0);
        EndOp(payload);
    }

    /// <summary>A polyline (7) or a convex fill (8): <paramref name="xy"/> holds x, y pairs in canvas units.</summary>
    public void CanvasPoly(byte shape, uint abgr, IReadOnlyList<float> xy, float thickness, bool closed)
    {
        int n = xy.Count / 2;
        int min = shape == HudFormat.ShapePolyline ? 2 : 3;
        if (n < min || n > HudFormat.MaxShapePoints)
            throw new ScriptRuntimeException($"{(shape == HudFormat.ShapePolyline ? "ImGui.CanvasPolyline" : "ImGui.CanvasConvexPolyFilled")}: {n} points ({min} to {HudFormat.MaxShapePoints})");
        if (_pointsThisPass + n > HudFormat.MaxCanvasPoints)
            throw new ScriptRuntimeException($"hud {Hud!.Name} drew more than {HudFormat.MaxCanvasPoints} polygon points");
        int payload = BeginOp(HudFormat.OpCanvasShape);
        U8(shape);
        U32(abgr);
        for (int i = 0; i < 6; i++) F32(0);
        F32(0);
        F32(thickness);
        U16((ushort)n);
        for (int i = 0; i < n * 2; i++) F32(xy[i]);
        if (shape == HudFormat.ShapePolyline) U32(closed ? 1u : 0u);   // ImDrawFlags.Closed
        EndOp(payload);
        _pointsThisPass += n;
    }

    /// <summary>An arc (a ring segment) about x, y from angle a0 to a1 (radians, clockwise from +x).</summary>
    public void CanvasArc(float x, float y, float radius, float a0, float a1, uint abgr, float thickness) =>
        CanvasShape(HudFormat.ShapeArc, abgr, x, y, radius, a0, a1, 0, 0, thickness);

    /// <summary>CanvasText with an alignment (the engine's bits: 1 centre x, 2 right, 4 centre y, 8 bottom).</summary>
    public void CanvasTextAligned(float x, float y, uint abgr, string text, byte align)
    {
        int payload = BeginOp(HudFormat.OpCanvasText);
        F32(x);
        F32(y);
        U32(abgr);
        Str(text ?? string.Empty);
        U8(align);
        EndOp(payload);
    }

    /// <summary>An icon (kind and id, as Image) in the rectangle x0, y0 - x1, y1 (canvas units).</summary>
    public void CanvasImage(byte kind, uint id, float x0, float y0, float x1, float y1, uint tint, float rounding)
    {
        int payload = BeginOp(HudFormat.OpCanvasImage);
        U8(kind);
        U32(id);
        F32(x0); F32(y0); F32(x1); F32(y1);
        U32(tint);
        F32(rounding);
        EndOp(payload);
    }

    /// <summary>A group of canvas shapes (clipped to its rectangle with <paramref name="clip"/>): an animation moves it as one.</summary>
    public void BeginCanvasGroup(float x0, float y0, float x1, float y1, bool clip)
    {
        int groups = 0;
        for (int i = _frameCount - 1; i > 0; i--)
            if (_frames[i].Kind == BlockKind.Group) groups++;
        if (groups >= HudFormat.MaxGroupDepth)
            throw new ScriptRuntimeException($"canvas groups and clip rects nested deeper than {HudFormat.MaxGroupDepth}");
        CheckDepth();
        int payload = BeginOp(HudFormat.OpCanvasGroup, HudFormat.OpHasBlock);
        F32(x0); F32(y0); F32(x1); F32(y1);
        U8(clip ? (byte)1 : (byte)0);
        EndOp(payload);
        OpenBlock(BlockKind.Group, _stackHash);
    }

    public void EndCanvasGroup(string endName) => CloseKind(BlockKind.Group, endName, "without a matching BeginCanvasGroup() or CanvasPushClipRect()");

    /// <summary>A drag source on the item before it; <paramref name="dragging"/> is what the engine last reported.</summary>
    public void BeginDragSource(uint key, uint flags, bool dragging)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpDragSource, HudFormat.OpHasBlock);
        U32(key);
        U32(flags);
        U8(dragging ? (byte)1 : (byte)0);
        EndOp(payload);
        OpenBlock(BlockKind.DragSource, _stackHash);
        _frames[_frameCount - 1].Key = key;
    }

    public void EndDragSource() => CloseKind(BlockKind.DragSource, "EndDragDropSource", "without a matching BeginDragDropSource()");

    /// <summary>The open drag source's key (SetDragDropPayload), or false outside one.</summary>
    public bool CurrentDragSource(out uint key, out bool hasPayload)
    {
        ref Frame top = ref _frames[_frameCount - 1];
        key = top.Kind == BlockKind.DragSource ? top.Key : 0;
        hasPayload = top.Kind == BlockKind.DragSource && top.Items > 0;
        return top.Kind == BlockKind.DragSource;
    }

    public void DragPayload(string type, string data)
    {
        int payload = BeginOp(HudFormat.OpDragPayload);
        Str(type);
        Str(data ?? string.Empty, HudFormat.MaxDragData);
        EndOp(payload);
        _frames[_frameCount - 1].Items++;
    }

    /// <summary>A drop target: kind 0 the item before it, 1 a rectangle in canvas units; the engine's highlight colours (0 = ImGui's) and rounding.</summary>
    public void BeginDropTarget(uint key, byte kind, float x0, float y0, float x1, float y1, uint highlight, uint fill, float rounding)
    {
        CheckDepth();
        int payload = BeginOp(HudFormat.OpDropTarget, HudFormat.OpHasBlock);
        U32(key);
        U8(kind);
        F32(x0); F32(y0); F32(x1); F32(y1);
        U32(highlight);
        U32(fill);
        F32(rounding);
        EndOp(payload);
        OpenBlock(BlockKind.DropTarget, _stackHash);
        _frames[_frameCount - 1].Key = key;
    }

    public void EndDropTarget() => CloseKind(BlockKind.DropTarget, "EndDragDropTarget", "without a matching BeginDragDropTarget()");

    /// <summary>The open drop target's key and how many types it accepts so far, or false outside one.</summary>
    public bool CurrentDropTarget(out uint key, out int accepts)
    {
        ref Frame top = ref _frames[_frameCount - 1];
        key = top.Kind == BlockKind.DropTarget ? top.Key : 0;
        accepts = top.Kind == BlockKind.DropTarget ? top.Items : 0;
        return top.Kind == BlockKind.DropTarget;
    }

    public void DropAccept(string type, uint flags)
    {
        int payload = BeginOp(HudFormat.OpDropAccept);
        Str(type);
        U32(flags);
        EndOp(payload);
        _frames[_frameCount - 1].Items++;
    }

    /// <summary>
    /// An animation for the next op that can take one (written just before it, wherever it is: after a
    /// PushID, a SameLine, a PushStyleColor). At most 4 on one op and 64 a pass.
    /// </summary>
    public void Animate(uint key, uint start, byte kind, byte flags, ushort styleColor, float time, float p1, float p2, uint color)
    {
        ScriptHud hud = Hud ?? throw new ScriptRuntimeException("ImGui calls only work inside a hud's OnRender");
        if (_animCount >= HudFormat.MaxAnimsPerOp)
            throw new ScriptRuntimeException($"ImGui.Animate: at most {HudFormat.MaxAnimsPerOp} animations on one item");
        if (_animsThisPass + _animCount >= HudFormat.MaxAnimations)
            throw new ScriptRuntimeException($"hud {hud.Name} asked for more than {HudFormat.MaxAnimations} animations");
        Span<byte> b = _anim.AsSpan(_animCount * AnimOpSize, AnimOpSize);
        b[0] = HudFormat.OpAnimate;
        b[1] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(b[2..], AnimOpSize - 4);
        BinaryPrimitives.WriteUInt32LittleEndian(b[4..], key);
        BinaryPrimitives.WriteUInt32LittleEndian(b[8..], start);
        b[12] = kind;
        b[13] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(b[14..], styleColor);
        BinaryPrimitives.WriteSingleLittleEndian(b[16..], float.IsFinite(time) ? time : 0f);
        BinaryPrimitives.WriteSingleLittleEndian(b[20..], float.IsFinite(p1) ? p1 : 0f);
        BinaryPrimitives.WriteSingleLittleEndian(b[24..], float.IsFinite(p2) ? p2 : 0f);
        BinaryPrimitives.WriteUInt32LittleEndian(b[28..], color);
        _animCount++;
    }

    /// <summary>Animations waiting for their target (the next op that can take one).</summary>
    public int PendingAnimations => _animCount;

    /// <summary>Writes the waiting Animate ops just before their target's header.</summary>
    private void FlushAnims(ScriptHud hud)
    {
        if (hud.OpCount + _animCount >= MaxOps)
            throw new ScriptRuntimeException($"hud {hud.Name} drew more than {MaxOps} items");
        int n = _animCount * AnimOpSize;
        Ensure(hud, n);
        _anim.AsSpan(0, n).CopyTo(hud.Scratch.AsSpan(hud.ScratchLength));
        hud.ScratchLength += n;
        hud.OpCount += _animCount;
        _animsThisPass += _animCount;
        _animCount = 0;
        CheckBytes();
    }

    /// <summary>Animations a block's end (or the pass's) left with nothing to animate go, with one note per hud.</summary>
    private void DropPendingAnims()
    {
        if (_animCount == 0) return;
        _animCount = 0;
        ScriptHud hud = Hud!;
        if (hud.AnimWarned) return;
        hud.AnimWarned = true;
        hud.Ctx.Host.Print($"hud {hud.Name}: ImGui.Animate applies to the next item or shape, and nothing followed it before its block or the pass ended");
    }

    private void CheckDepth()
    {
        if (Depth + 1 > MaxDepth)
            throw new ScriptRuntimeException($"ImGui calls nested deeper than {MaxDepth}");
    }

    // ── Writing ─────────────────────────────────────────────────────────

    /// <summary>key + label.</summary>
    private void Keyed(uint key, string label)
    {
        U32(key);
        Str(label ?? string.Empty);
        NoteKey(Hud!, key, label ?? string.Empty);
        if (CanReportItem(_curCode)) _lastItemKey = key;
    }

    private int BeginOp(byte code, byte opFlags = 0)
    {
        ScriptHud hud = Hud ?? throw new ScriptRuntimeException("ImGui calls only work inside a hud's OnRender");
        CheckBelongs(code);
        if (_animCount > 0 && IsAnimTarget(code)) FlushAnims(hud);   // op level 5: its animations go just before it
        if (hud.OpCount >= MaxOps)
            throw new ScriptRuntimeException($"hud {hud.Name} drew more than {MaxOps} items");
        hud.OpCount++;
        _curCode = code;
        if (IsItemCode(code))
        {
            _lastItemAt = hud.ScratchLength;   // this op's header (its flags byte follows the code)
            _lastItemKey = 0;                  // Keyed sets it for an item that has one
        }
        Ensure(hud, 4);
        hud.Scratch[hud.ScratchLength++] = code;
        hud.Scratch[hud.ScratchLength++] = opFlags;
        hud.ScratchLength += 2;                 // PayloadLength, patched by EndOp
        return hud.ScratchLength;
    }

    private void EndOp(int payloadStart)
    {
        ScriptHud hud = Hud!;
        int length = hud.ScratchLength - payloadStart;
        if (length > HudFormat.MaxPayload)
            throw new ScriptRuntimeException($"hud {hud.Name}: one item is over {HudFormat.MaxPayload / 1024} KB (too many or too long combo items?)");
        BinaryPrimitives.WriteUInt16LittleEndian(hud.Scratch.AsSpan(payloadStart - 2), (ushort)length);
        CheckBytes();
    }

    /// <summary>
    /// The body so far must leave room for the End op (4 bytes), so the whole list stays within
    /// MaxBytes, the engine's per-window limit. Checked after every op and after a block's
    /// BlockLength field (written after its op): a list over the limit is refused by the engine,
    /// which refuses the whole submit, every hud's included.
    /// </summary>
    private void CheckBytes()
    {
        ScriptHud hud = Hud!;
        if (hud.ScratchLength > MaxBytes - 4)
            throw new ScriptRuntimeException($"hud {hud.Name} drew more than {MaxBytes / 1024} KB");
    }

    private static void Ensure(ScriptHud hud, int extra)
    {
        if (hud.ScratchLength + extra <= hud.Scratch.Length) return;
        int size = hud.Scratch.Length;
        while (size < hud.ScratchLength + extra) size *= 2;
        Array.Resize(ref hud.Scratch, size);
    }

    private void U8(byte v)
    {
        ScriptHud hud = Hud!;
        Ensure(hud, 1);
        hud.Scratch[hud.ScratchLength++] = v;
    }

    private void U16(ushort v)
    {
        ScriptHud hud = Hud!;
        Ensure(hud, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(hud.Scratch.AsSpan(hud.ScratchLength), v);
        hud.ScratchLength += 2;
    }

    private void U32(uint v)
    {
        ScriptHud hud = Hud!;
        Ensure(hud, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(hud.Scratch.AsSpan(hud.ScratchLength), v);
        hud.ScratchLength += 4;
    }

    private void I32(int v)
    {
        ScriptHud hud = Hud!;
        Ensure(hud, 4);
        BinaryPrimitives.WriteInt32LittleEndian(hud.Scratch.AsSpan(hud.ScratchLength), v);
        hud.ScratchLength += 4;
    }

    /// <summary>A finite f32; NaN and infinities are written as 0 (the engine refuses them).</summary>
    private void F32(float v)
    {
        ScriptHud hud = Hud!;
        Ensure(hud, 4);
        BinaryPrimitives.WriteSingleLittleEndian(hud.Scratch.AsSpan(hud.ScratchLength), float.IsFinite(v) ? v : 0f);
        hud.ScratchLength += 4;
    }

    /// <summary>str: u16 length + UTF-8, cut to <paramref name="maxBytes"/> (at most 4 KB) on a character boundary.</summary>
    private void Str(string s, int maxBytes = HudFormat.MaxString)
    {
        ScriptHud hud = Hud!;
        s ??= string.Empty;
        maxBytes = Math.Clamp(maxBytes, 0, HudFormat.MaxString);
        // Only the first maxBytes characters can reach the first maxBytes bytes, so a huge
        // string (string.rep) costs O(maxBytes) here, not O(its length), and allocates nothing.
        ReadOnlySpan<char> src = HudFormat.Prefix(s, maxBytes);
        Ensure(hud, 2 + Encoding.UTF8.GetMaxByteCount(src.Length));
        int at = hud.ScratchLength + 2;
        Span<byte> dst = hud.Scratch.AsSpan(at);
        int n = HudFormat.CutUtf8(dst[..Encoding.UTF8.GetBytes(src, dst)], maxBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(hud.Scratch.AsSpan(hud.ScratchLength), (ushort)n);
        hud.ScratchLength = at + n;
    }
}
