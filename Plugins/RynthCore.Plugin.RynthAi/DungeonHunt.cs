using System;
using System.Collections.Generic;
using System.Linq;

namespace RynthCore.Plugin.RynthAi;

/// <summary>
/// Dungeon hunting (2026-11-28, Tom: "Outdoor hunt works exceptionally well. I do like the idea of patrol mode but it
/// would need to be dynamic and go towards monsters rather than routing the whole dungeon"): the outdoor hunt's way
/// (walk to the next monster) inside a dungeon, with looking for them in place of the patrol's walk through every room.
///
/// What the client is told rests on the server's rule (ACE / DreamWeave Physics/Common/ObjectMaint.cs): in a dungeon
/// cell a player is sent the objects in that cell and in the cells on its visible-cell list (cell.dat, the
/// <see cref="DungeonNavNode.Visible"/> list), a new one only within <see cref="ClampM"/> (InitialClamp, flat), and the
/// client drops an object that has been out of those cells for <see cref="CullSec"/> (DestructionTime). So a cell on
/// the list of a cell you stood in, near enough, holds no monster unless the client knows one there: it is seen,
/// without walking into it. Pure: the plugin (RynthAiPlugin.DunHunt.cs) passes the map, the walking distances from
/// the character's cell (shut doors, portals' openings and lava/acid left out), the monsters combat would fight and
/// the clock, and lays the walk a <see cref="Decision"/> asks for.
///
/// The next goal, in order:
///   1. a monster the client knows, reachable on foot: the highest Priority, then the shortest walk;
///   2. where a monster was last seen, when the client has dropped it (out of sight 25 s) and it wasn't killed: kept
///      until the character has been there (or right by, <see cref="GoneNearM"/>). Chosen before a monster the client
///      knows only when its walk is more than <see cref="SwitchShorterYd"/> shorter. A monster walked to that the
///      client drops stays the goal (its last spot), and on the way to a last-seen spot another monster takes over only
///      as it would from a monster (shorter by SwitchShorterYd): the walk doesn't turn round each time the client's
///      list comes and goes (12-11);
///   3. the look-out: the cell from which the most cells not seen yet would be seen, a near one first (the count
///      over 1 + walk / <see cref="LookFarYd"/>); entering it isn't needed, so most rooms are only looked into;
///   4. nothing of that left: the cells seen longest ago are looked at again (<see cref="MaxRelooks"/> times);
///   5. then what only a jump down reaches (<see cref="Beyond"/>, the plugin tries the jumps): one way, so last;
///   6. done: it waits, and starts again when a monster shows (a wave, one that walked into view).
///
/// The rounds (2026-12-11, Tom: "Patrol should constantly be evaluating and changing based on dungeon conditions,
/// where the monsters are, where they are anticipated to spawn"; "Ignore wings without monsters"): every cell a
/// monster was found in is a <see cref="Haunt"/>, with when its last monster went and how long the next one took to
/// show. With <see cref="Rounds"/> on (/ra dunhunt rounds; off, the hunt is as it was: scripts wait for its "nothing
/// left"), once monsters have been found 3, 4 and 6 give way to the rounds: the goal is the haunt (or the look-out)
/// that is worth the most monsters per second of getting there, the wait for it to be back counted
/// (<see cref="BestHaunt"/>); a haunt found empty when it was due is due later (the wait grows by a quarter each
/// time, so one that never comes back is soon left alone), one found full again sooner is due sooner. Cells where no
/// monster was ever found are not gone back to, except for a look every <see cref="ColdRelookSec"/> when the next
/// haunt is more than <see cref="SpareForLookSec"/> from being back. Turning back the way it came costs
/// <see cref="ReverseYd"/> of walk, so of two goals worth the same the one straight on is taken.
/// </summary>
internal sealed class DungeonHunt
{
    /// <summary>ACE ObjectMaint.InitialClamp_Dist: a new object is sent only this close (metres, flat).</summary>
    public const double ClampM = 112.5;
    /// <summary>A cell counts as seen when its middle is this close: under the clamp, for the cell's own size.</summary>
    public const double SeenReachM = 90;
    /// <summary>ACE ObjectMaint.DestructionTime: the client drops an object this long out of sight.</summary>
    public const double CullSec = 25;

    /// <summary>A look-out's count of new cells is divided by (1 + its walk / this): twice as far counts a third.</summary>
    public double LookFarYd { get; set; } = 40;
    /// <summary>The walk to a monster is laid again when it has moved this far (yd) from where the walk ends.</summary>
    public double ReplanMovedYd { get; set; } = 4;
    /// <summary>And at least this often while walking to one (it may have turned a corner).</summary>
    public double ReplanMaxSec { get; set; } = 8;
    /// <summary>At the walk's end: within this (yd, flat) of the goal.</summary>
    public double ArrivedYd { get; set; } = 2.5;
    /// <summary>At a monster this long with no fight (something between, combat won't take it): it is left.</summary>
    public double NoFightSec { get; set; } = 4;
    /// <summary>A monster or a cell that couldn't be walked to (or fought) is left this long.</summary>
    public double SkipSec { get; set; } = 90;
    /// <summary>A last-seen spot is forgotten after this long.</summary>
    public double RememberSec { get; set; } = 600;
    /// <summary>Its cell in view from close by (<see cref="GoneNearM"/>) this long and the monster not back: it isn't there any more.</summary>
    public double ForgetInViewSec { get; set; } = 3;
    /// <summary>A monster gone from the client is taken to be gone for good (not just out of sight) only when its cell is
    /// in view from this close (m, flat, on the character's level). Farther off the client's list comes and goes as the
    /// character moves (Thread 0x03A0, 12-11: golems 60 to 110 yd off dropped and listed again within the minute, and
    /// the walk turned round for each): those are gone to.</summary>
    public double GoneNearM { get; set; } = 25;
    /// <summary>"On the character's level": within this of its height (m).</summary>
    public double GoneNearZ { get; set; } = 4;
    /// <summary>A monster combat left (dead, ignored) that the client drops within this (s) is dead, wherever it was.</summary>
    public double LeftSec { get; set; } = 30;
    /// <summary>With nothing left, cells seen this long ago count as not seen (a monster may have walked in since).</summary>
    public double RelookAfterSec { get; set; } = 180;
    public int MaxRelooks { get; set; } = 2;
    /// <summary>A better monster replaces the one walked to only when its walk is this much shorter (no dithering).</summary>
    public double SwitchShorterYd { get; set; } = 20;

    // The rounds.
    /// <summary>On: the rounds. Off (as <see cref="Start"/> leaves it unless asked): the hunt waits when everything has been looked at.</summary>
    public bool Rounds { get; set; }
    /// <summary>A haunt whose monsters have never been seen to come back is taken to be back after this long.</summary>
    public double DefaultRespawnSec { get; set; } = 300;
    public double MinRespawnSec { get; set; } = 20;
    public double MaxRespawnSec { get; set; } = 3600;
    /// <summary>A haunt seen still empty this long after its last monster went is forgotten.</summary>
    public double ForgetHauntSec { get; set; } = 3600;
    /// <summary>The character's run, for the time a walk takes (yd a second).</summary>
    public double RunYdPerSec { get; set; } = 4;
    /// <summary>Added to every goal's time (s): what stopping, turning and starting costs, so a goal a step away isn't everything.</summary>
    public double GoalFixedSec { get; set; } = 5;
    /// <summary>A goal whose walk starts back the way the character came counts as this much farther (yd).</summary>
    public double ReverseYd { get; set; } = 25;
    /// <summary>With the next haunt this far (s) from being back on arrival, cells seen long ago are looked at meanwhile.</summary>
    public double SpareForLookSec { get; set; } = 45;
    /// <summary>... the cells seen this long ago or more (where no monster was found: a wing without monsters is left alone).</summary>
    public double ColdRelookSec { get; set; } = 900;

    internal enum GoalKind { None = 0, Monster = 1, LastSeen = 2, Look = 3, Jump = 4, Haunt = 5 }

    /// <summary>Where to go: the monster (Id), the spot (world metres), its cell, and why.</summary>
    internal readonly record struct Goal(GoalKind Kind, int Id, uint Cell, double X, double Y, double Z, string Name = "",
                                         int Gain = 0, double WalkYd = 0, string Why = "")
    {
        public static readonly Goal Nothing = new(GoalKind.None, 0, 0, 0, 0, 0);
    }

    internal enum Act { Keep, Walk, Idle }

    /// <summary>What to do: keep walking, walk to <see cref="Goal"/> (laid again when Replan on the same goal), or wait.</summary>
    internal readonly record struct Decision(Act Act, Goal Goal, bool Replan = false);

    private sealed class Sighting
    {
        public int Id;
        public string Name = "";
        public uint Cell;
        public double X, Y, Z;
        public DateTime At;
        public bool Live;
        public DateTime? InViewSince;
        public uint Haunt;
        public int Priority;
    }

    /// <summary>
    /// A cell monsters have been found in. <see cref="Live"/>: the ones there now (or remembered out of sight);
    /// <see cref="EmptySince"/>: when the last of them went. How long the next takes to show is bracketed:
    /// <see cref="LoSec"/> the longest it was seen still empty, <see cref="HiSec"/> the shortest it was found full again.
    /// </summary>
    internal sealed class Haunt
    {
        public uint Cell;
        public double X, Y, Z;
        public string Name = "";
        public int Live, MaxLive = 1, Found;
        public DateTime? EmptySince;
        public DateTime CheckedAt;
        public double LoSec, HiSec;
        public readonly HashSet<int> Ids = new();
    }

    public bool Active { get; private set; }
    public uint Landblock { get; private set; }
    public Goal Current { get; private set; } = Goal.Nothing;
    public int Relooks { get; private set; }
    /// <summary>Nothing left to go to (it waits).</summary>
    public bool Done { get; private set; }
    public string Note { get; private set; } = "";

    private readonly Dictionary<uint, DateTime> _seenAt = new();
    private readonly HashSet<uint> _inView = new();
    private double _meX, _meY, _meZ = double.NaN;                 // where the character was at the last See
    private readonly Dictionary<int, DateTime> _left = new();     // monsters combat left (dead, ignored), and when
    private readonly Dictionary<int, Sighting> _sightings = new();
    private readonly Dictionary<int, DateTime> _skip = new();
    private readonly Dictionary<uint, DateTime> _skipCell = new();
    private readonly Dictionary<uint, Haunt> _haunts = new();
    private uint _lastCell, _cameFrom;
    private IReadOnlyDictionary<uint, uint>? _firstHop;
    private DateTime _walkedAt;
    private (double X, double Y, double Z) _walkedTo;
    private DateTime _arrivedAt = DateTime.MinValue;
    private readonly List<string> _notes = new();

    internal IReadOnlyList<string> PendingNotes => _notes;
    internal void ClearNotes() => _notes.Clear();
    private void Say(string note) { Note = note; _notes.Add(note); }

    public int SeenCount => _seenAt.Count;
    public int RememberedCount => _sightings.Values.Count(s => !s.Live);
    public int HauntCount => _haunts.Count;
    internal IReadOnlyCollection<Haunt> Haunts => _haunts.Values;
    internal Haunt? HauntAt(uint cell) => _haunts.TryGetValue(cell, out var h) ? h : null;
    public IReadOnlySet<uint> InView => _inView;
    public bool IsSeen(uint cell) => _seenAt.ContainsKey(cell);

    public void Start(uint landblock, bool rounds = false)
    {
        Active = true;
        Rounds = rounds;
        Landblock = landblock;
        Current = Goal.Nothing;
        Relooks = 0;
        Done = false;
        Note = "";
        _seenAt.Clear();
        _inView.Clear();
        _left.Clear();
        _meZ = double.NaN;
        _sightings.Clear();
        _skip.Clear();
        _skipCell.Clear();
        _haunts.Clear();
        _lastCell = _cameFrom = 0;
        _firstHop = null;
        _arrivedAt = DateTime.MinValue;
        _notes.Clear();
    }

    public void Stop()
    {
        Active = false;
        Current = Goal.Nothing;
    }

    /// <summary>A fight, loot or buffs have the character (the hunt isn't asked): the time at a monster with no fight starts again.</summary>
    public void Busy() => _arrivedAt = DateTime.MinValue;

    public void Skip(int id, DateTime now, double sec = -1) => _skip[id] = now.AddSeconds(sec < 0 ? SkipSec : sec);
    public void SkipCell(uint cell, DateTime now, double sec = -1) => _skipCell[cell] = now.AddSeconds(sec < 0 ? SkipSec : sec);

    /// <summary>The current goal couldn't be walked to (no route, stuck for good): left, and the next one chosen next tick.</summary>
    public void GoalFailed(DateTime now, string why)
    {
        var g = Current;
        if (g.Kind == GoalKind.None) return;
        if (g.Kind == GoalKind.Monster) Skip(g.Id, now);
        else if (g.Kind == GoalKind.LastSeen) Forget(g.Id, now);
        else SkipCell(g.Cell, now);
        Say($"{Describe(g)} left: {why}");
        Current = Goal.Nothing;
    }

    private bool Skipped(int id, DateTime now)
    {
        if (!_skip.TryGetValue(id, out var until)) return false;
        if (now < until) return true;
        _skip.Remove(id);
        return false;
    }

    private bool CellSkipped(uint cell, DateTime now)
    {
        if (!_skipCell.TryGetValue(cell, out var until)) return false;
        if (now < until) return true;
        _skipCell.Remove(cell);
        return false;
    }

    // ── What the character sees ─────────────────────────────────────────────

    /// <summary>The cells a cell sees: its visible-cell list, or (a map without the list) the cells next door.</summary>
    internal static IEnumerable<uint> SeenFrom(DungeonNavNode n) => n.Visible ?? (IEnumerable<uint>)n.Neighbors;

    internal static (double X, double Y) Middle(DungeonNavNode n) => (DungeonGeometry.NavToWorld(n.EW), DungeonGeometry.NavToWorld(n.NS));

    private static double Flat(double ax, double ay, double bx, double by) => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    /// <summary>
    /// The character stands in <paramref name="meCell"/> at (x, y): that cell and those it sees, near enough, are seen
    /// now (<see cref="InView"/>) and marked seen.
    /// </summary>
    public void See(DateTime now, Dictionary<uint, DungeonNavNode> graph, uint meCell, double x, double y, double z = double.NaN)
    {
        (_meX, _meY, _meZ) = (x, y, z);
        _inView.Clear();
        if (!graph.TryGetValue(meCell, out var me)) return;
        if (meCell != _lastCell) { _cameFrom = _lastCell; _lastCell = meCell; }
        _inView.Add(meCell);
        foreach (uint c in SeenFrom(me))
        {
            if (!graph.TryGetValue(c, out var n)) continue;
            var (cx, cy) = Middle(n);
            if (Flat(cx, cy, x, y) <= SeenReachM) _inView.Add(c);
        }
        foreach (uint c in _inView) _seenAt[c] = now;
    }

    /// <summary>
    /// The monsters combat would fight now. One gone from the list: <paramref name="known"/> true (the client still has
    /// it, or combat took it for dead) = not one to fight any more, forgotten. Else the client dropped it: gone for good
    /// when its cell is in view from close by (it died there, by something else's doing) or combat had just left it;
    /// otherwise out of sight, and its spot is kept until the character has been there.
    /// </summary>
    public void Observe(DateTime now, IReadOnlyList<OutdoorHunt.Candidate> monsters, Func<int, bool> known)
    {
        var live = new HashSet<int>();
        foreach (var c in monsters)
        {
            if ((c.Cell >> 16) != Landblock) continue;
            live.Add(c.Id);
            if (!_sightings.TryGetValue(c.Id, out var s))
            {
                _sightings[c.Id] = s = new Sighting { Id = c.Id };
                s.Haunt = Found(now, c);
            }
            s.Name = c.Name;
            s.Cell = c.Cell;
            (s.X, s.Y, s.Z) = (c.Pos.X, c.Pos.Y, c.Pos.Z);
            s.At = now;
            s.Live = true;
            s.InViewSince = null;
            s.Priority = c.Priority;
        }
        if (_left.Count > 0)
            foreach (int id in _left.Where(kv => (now - kv.Value).TotalSeconds > LeftSec).Select(kv => kv.Key).ToList()) _left.Remove(id);
        foreach (var s in _sightings.Values.ToList())
        {
            if (live.Contains(s.Id)) continue;
            if (s.Live)
            {
                // Just gone. Still with the client, or combat's kill: it isn't one to fight (dead, ignored, left for now).
                s.Live = false;
                if (known(s.Id)) { _left[s.Id] = now; Forget(s.Id, now); continue; }
                // Dropped by the client. Right here in view, or one combat had just left (a kill's body outlasting
                // combat's own wait): it died or went (a corpse is another object). Else out of sight: kept.
                if (_left.ContainsKey(s.Id) || NearInView(s)) { Forget(s.Id, now); continue; }
                s.At = now;
                continue;
            }
            if ((now - s.At).TotalSeconds > RememberSec) { Forget(s.Id, now); continue; }
            if (NearInView(s))
            {
                s.InViewSince ??= now;
                if ((now - s.InViewSince.Value).TotalSeconds >= ForgetInViewSec) Forget(s.Id, now);
            }
            else s.InViewSince = null;
        }
    }

    /// <summary>The sighting's cell is in view and the character close by on its level: a monster there would be known.</summary>
    private bool NearInView(Sighting s)
        => _inView.Contains(s.Cell) && Flat(_meX, _meY, s.X, s.Y) <= GoneNearM && (double.IsNaN(_meZ) || Math.Abs(_meZ - s.Z) <= GoneNearZ);

    // ── Where monsters are found (the rounds) ───────────────────────────────

    /// <summary>A monster the hunt hadn't got: its cell is a haunt (made here, or one more found in it). A new one
    /// (another id: a monster back by the same id was only left out for a while) in a haunt that stood empty is how
    /// long that haunt takes at most.</summary>
    private uint Found(DateTime now, OutdoorHunt.Candidate c)
    {
        if (!_haunts.TryGetValue(c.Cell, out var h))
            _haunts[c.Cell] = h = new Haunt { Cell = c.Cell, X = c.Pos.X, Y = c.Pos.Y, Z = c.Pos.Z };
        h.Name = c.Name;
        if (h.Ids.Add(c.Id))
        {
            h.Found++;
            if (h.Live == 0 && h.EmptySince is { } since)
            {
                double gap = Math.Max((now - since).TotalSeconds, MinRespawnSec);
                if (gap < h.LoSec) h.LoSec = 0;   // back sooner than it was once seen empty: that wait was something else's doing
                h.HiSec = h.HiSec <= 0 ? gap : Math.Min(h.HiSec, gap);
            }
        }
        h.Live++;
        if (h.Live > h.MaxLive) h.MaxLive = h.Live;
        h.EmptySince = null;
        return h.Cell;
    }

    /// <summary>A sighting dropped (it died, or isn't where it was last seen): its haunt has one fewer, and stands
    /// empty from now when that was the last.</summary>
    private void Forget(int id, DateTime now)
    {
        if (!_sightings.Remove(id, out var s) || !_haunts.TryGetValue(s.Haunt, out var h)) return;
        if (h.Live > 0) h.Live--;
        if (h.Live == 0) { h.EmptySince = now; h.CheckedAt = now; }
    }

    /// <summary>How long the haunt's next monster is taken to need from when the last went (s).</summary>
    internal double RespawnSec(Haunt h)
    {
        double est = h.HiSec > 0 && h.LoSec < h.HiSec ? (h.LoSec > 0 ? (h.LoSec + h.HiSec) / 2 : h.HiSec * 0.8)
                   : h.LoSec > 0 ? h.LoSec * 1.25
                   : DefaultRespawnSec;
        return Math.Clamp(est, MinRespawnSec, MaxRespawnSec);
    }

    /// <summary>When the haunt's next monster is expected (null: one is there, or none has been yet).</summary>
    internal DateTime? DueAt(Haunt h) => h.Live > 0 || h.EmptySince is not { } since ? null : since.AddSeconds(RespawnSec(h));

    /// <summary>Haunts in view that were due and are still empty (the client knows no monster there): due later.
    /// One empty for <see cref="ForgetHauntSec"/> is forgotten.</summary>
    private void SeeEmptyHaunts(DateTime now)
    {
        List<uint>? gone = null;
        foreach (var h in _haunts.Values)
        {
            if (h.Live > 0 || h.EmptySince is not { } since || !_inView.Contains(h.Cell)) continue;
            if (now < since.AddSeconds(RespawnSec(h))) continue;
            h.LoSec = Math.Max(h.LoSec, (now - since).TotalSeconds);
            h.CheckedAt = now;
            if (h.LoSec >= ForgetHauntSec) (gone ??= new List<uint>()).Add(h.Cell);
        }
        if (gone == null) return;
        foreach (uint c in gone)
        {
            Say($"'{_haunts[c].Name}' in {c:X8} hasn't been back in {ForgetHauntSec / 60:0} min: its spot is left alone");
            _haunts.Remove(c);
        }
    }

    /// <summary>The walk to a cell (yd), with <see cref="ReverseYd"/> more when it starts back the way the character came.</summary>
    private double WalkEff(uint cell, double w)
        => _firstHop != null && _cameFrom != 0 && _firstHop.TryGetValue(cell, out uint hop) && hop == _cameFrom ? w + ReverseYd : w;

    /// <summary>
    /// The haunt worth the most monsters per second of getting there: the most it has held at once, over the walk
    /// (<see cref="WalkEff"/>, at <see cref="RunYdPerSec"/>), the wait there until it is due and <see cref="GoalFixedSec"/>.
    /// <paramref name="waitSec"/>: that wait; <paramref name="rate"/>: monsters a second. Nothing when there is none to go to.
    /// </summary>
    internal Goal BestHaunt(DateTime now, IReadOnlyDictionary<uint, double> walk, uint meCell, out double waitSec, out double rate)
    {
        waitSec = 0; rate = 0;
        Goal best = Goal.Nothing;
        if (!Rounds) return best;
        foreach (var h in _haunts.Values)
        {
            if (DueAt(h) is not { } due || CellSkipped(h.Cell, now)) continue;
            double w = h.Cell == meCell ? 0 : walk.TryGetValue(h.Cell, out double d) ? d : double.MaxValue;
            if (w == double.MaxValue) continue;
            double travel = WalkEff(h.Cell, w) / RunYdPerSec;
            double wait = Math.Max(0, (due - now).TotalSeconds - travel);
            double r = h.MaxLive / (travel + wait + GoalFixedSec);
            if (r > rate || (r == rate && w < best.WalkYd))
            {
                rate = r; waitSec = wait;
                best = new Goal(GoalKind.Haunt, 0, h.Cell, h.X, h.Y, h.Z, h.Name, Gain: h.MaxLive, WalkYd: w,
                                Why: wait > 0 ? $"back in about {wait + travel:0} s, {w:0} yd on foot" : $"due back, {w:0} yd on foot");
            }
        }
        return best;
    }

    /// <summary>What a look-out is worth, monsters a second: the cells it would show at the monsters found per cell seen so far.</summary>
    private double LookRate(Goal look)
    {
        int found = 0;
        foreach (var h in _haunts.Values) found += h.Found;
        double perCell = Math.Clamp(found / (double)Math.Max(1, _seenAt.Count), 0.02, 1);
        return look.Gain * perCell / (WalkEff(look.Cell, look.WalkYd) / RunYdPerSec + GoalFixedSec);
    }

    /// <summary>The new cells <paramref name="cell"/> would show (not seen yet, near enough to its middle).</summary>
    internal int Gain(Dictionary<uint, DungeonNavNode> graph, uint cell)
    {
        if (!graph.TryGetValue(cell, out var n)) return 0;
        int gain = _seenAt.ContainsKey(cell) ? 0 : 1;
        var (x, y) = Middle(n);
        foreach (uint v in SeenFrom(n))
        {
            if (_seenAt.ContainsKey(v) || !graph.TryGetValue(v, out var o)) continue;
            var (vx, vy) = Middle(o);
            if (Flat(vx, vy, x, y) <= SeenReachM) gain++;
        }
        return gain;
    }

    // ── Choosing ────────────────────────────────────────────────────────────

    /// <summary>
    /// The next walk. <paramref name="walk"/>: yards on foot from the character's cell to each cell it can walk to (what
    /// isn't in it can't be). <paramref name="me"/>: world metres. <paramref name="fighting"/>: combat has a target.
    /// </summary>
    /// <param name="firstHop">For each cell walked to, the cell next to the character's the walk starts through (null: not known).</param>
    public Decision Tick(DateTime now, Dictionary<uint, DungeonNavNode> graph, IReadOnlyDictionary<uint, double> walk,
                         uint meCell, OutdoorHunt.Vec me, IReadOnlyList<OutdoorHunt.Candidate> monsters, bool fighting,
                         IReadOnlyDictionary<uint, uint>? firstHop = null)
    {
        if (!Active) return new Decision(Act.Idle, Goal.Nothing);
        _firstHop = firstHop;
        SeeEmptyHaunts(now);
        var best = BestMonster(now, walk, meCell, me, monsters, out int bestPri);
        var cur = Current;

        // Walking to a monster: kept while it is one to fight and can be walked to; laid again when it moved.
        if (cur.Kind == GoalKind.Monster)
        {
            var still = monsters.FirstOrDefault(m => m.Id == cur.Id);
            bool listed = still.Id == cur.Id;
            // The client dropped it (out of sight as the character moved) and it is remembered: the same walk, to where it
            // was last seen. No other goal is looked for: the list coming and going mustn't turn the walk round.
            if (!listed && _sightings.TryGetValue(cur.Id, out var gone) && !gone.Live && !Skipped(cur.Id, now)
                && (gone.Cell == meCell || walk.ContainsKey(gone.Cell)))
            {
                cur = Current = cur with { Kind = GoalKind.LastSeen, Cell = gone.Cell, X = gone.X, Y = gone.Y, Z = gone.Z, Why = "the client dropped it on the way" };
                Say($"{Describe(cur)}: dropped by the client on the way, going on to its spot");
                // The walk was laid to where it stood then: laid again when that isn't its last spot.
                if (Flat(gone.X, gone.Y, _walkedTo.X, _walkedTo.Y) > 0.5 || Math.Abs(gone.Z - _walkedTo.Z) > 1) return WalkTo(now, cur, replan: true);
            }
            else if (listed && walk.ContainsKey(still.Cell) && !Skipped(cur.Id, now))
            {
                bool better = best.Kind == GoalKind.Monster && best.Id != cur.Id && best.WalkYd + SwitchShorterYd < WalkYd(walk, meCell, me, still);
                if (!better)
                {
                    if (Flat(me.X, me.Y, still.Pos.X, still.Pos.Y) <= ArrivedYd && Math.Abs(me.Z - still.Pos.Z) < 3)
                    {
                        if (fighting) _arrivedAt = DateTime.MinValue;
                        else if (_arrivedAt == DateTime.MinValue) _arrivedAt = now;
                        else if ((now - _arrivedAt).TotalSeconds >= NoFightSec)
                        {
                            GoalFailed(now, $"at it {NoFightSec:0} s and no fight (something between)");
                            return Choose(now, graph, walk, meCell, me, monsters);
                        }
                        return new Decision(Act.Keep, cur);
                    }
                    _arrivedAt = DateTime.MinValue;
                    double moved = Flat(still.Pos.X, still.Pos.Y, _walkedTo.X, _walkedTo.Y);
                    if (moved >= ReplanMovedYd || (now - _walkedAt).TotalSeconds >= ReplanMaxSec)
                        return WalkTo(now, cur with { Cell = still.Cell, X = still.Pos.X, Y = still.Pos.Y, Z = still.Pos.Z, WalkYd = WalkYd(walk, meCell, me, still) }, replan: true);
                    return new Decision(Act.Keep, cur);
                }
            }
            if (cur.Kind == GoalKind.Monster) return Choose(now, graph, walk, meCell, me, monsters);
        }

        if (cur.Kind == GoalKind.LastSeen)
        {
            if (!_sightings.TryGetValue(cur.Id, out var s) || Skipped(cur.Id, now)) return Choose(now, graph, walk, meCell, me, monsters);
            if (s.Live)
            {
                // Listed again: the same goal, a monster to walk to once more (laid to where it is now).
                var back = monsters.FirstOrDefault(m => m.Id == cur.Id);
                double bw = back.Id == cur.Id ? WalkYd(walk, meCell, me, back) : double.MaxValue;
                if (bw == double.MaxValue) return Choose(now, graph, walk, meCell, me, monsters);
                bool better = best.Kind == GoalKind.Monster && best.Id != cur.Id
                              && (bestPri > back.Priority || (bestPri == back.Priority && best.WalkYd + SwitchShorterYd < bw));
                if (better) return Choose(now, graph, walk, meCell, me, monsters);
                Say($"'{back.Name}' 0x{(uint)back.Id:X8} is listed again in {back.Cell:X8}: on to it");
                return WalkTo(now, new Goal(GoalKind.Monster, back.Id, back.Cell, back.Pos.X, back.Pos.Y, back.Pos.Z, back.Name, WalkYd: bw, Why: $"{bw:0} yd on foot"), replan: true);
            }
            if (Arrived(me, cur))
            {
                Forget(cur.Id, now);   // here, and it isn't
                Say($"{Describe(cur)}: not there any more");
                return Choose(now, graph, walk, meCell, me, monsters);
            }
            double cw = s.Cell == meCell ? Flat(me.X, me.Y, s.X, s.Y) : walk.TryGetValue(s.Cell, out double w0) ? w0 : double.MaxValue;
            if (cw == double.MaxValue) return Choose(now, graph, walk, meCell, me, monsters);
            // As on the way to a monster: another one takes over only when it is the higher Priority, or its walk shorter
            // by more than SwitchShorterYd. (A listed one any nearer than that took over at first: with two monsters each
            // in view only from near the other's spot, the walk went back and forth between them without end.)
            if (best.Kind == GoalKind.Monster && (bestPri > s.Priority || (bestPri == s.Priority && best.WalkYd + SwitchShorterYd < cw)))
                return Choose(now, graph, walk, meCell, me, monsters);
            return new Decision(Act.Keep, cur);
        }

        // Going to look (or back to a haunt, or down a jump): a monster to fight comes first.
        if (best.Kind == GoalKind.Monster) return Choose(now, graph, walk, meCell, me, monsters);

        if (cur.Kind == GoalKind.Look)
        {
            // What it was to show is seen (on the way there, mostly): the next one.
            if (Gain(graph, cur.Cell) == 0 || Arrived(me, cur) || !walk.ContainsKey(cur.Cell))
            {
                if (Arrived(me, cur)) SkipCell(cur.Cell, now);
                return Choose(now, graph, walk, meCell, me, monsters);
            }
            return new Decision(Act.Keep, cur);
        }

        if (cur.Kind == GoalKind.Haunt)
        {
            // Kept on the way there and while waiting at it; chosen again when a monster is back in it (not one to walk
            // to, or the walk above would have it), it can't be walked to, or it was due and is seen empty (due later).
            if (!_haunts.TryGetValue(cur.Cell, out var h) || h.Live > 0 || h.CheckedAt == now
                || (cur.Cell != meCell && !walk.ContainsKey(cur.Cell)) || CellSkipped(cur.Cell, now))
                return Choose(now, graph, walk, meCell, me, monsters);
            return new Decision(Act.Keep, cur);
        }

        if (cur.Kind == GoalKind.Jump) return Arrived(me, cur) ? Choose(now, graph, walk, meCell, me, monsters) : new Decision(Act.Keep, cur);

        return Choose(now, graph, walk, meCell, me, monsters);
    }

    private bool Arrived(OutdoorHunt.Vec me, Goal g) => Flat(me.X, me.Y, g.X, g.Y) <= ArrivedYd && Math.Abs(me.Z - g.Z) < 3;

    private static double WalkYd(IReadOnlyDictionary<uint, double> walk, uint meCell, OutdoorHunt.Vec me, OutdoorHunt.Candidate c)
        => c.Cell == meCell ? Flat(me.X, me.Y, c.Pos.X, c.Pos.Y) : walk.TryGetValue(c.Cell, out double w) ? w : double.MaxValue;

    private Goal BestMonster(DateTime now, IReadOnlyDictionary<uint, double> walk, uint meCell, OutdoorHunt.Vec me, IReadOnlyList<OutdoorHunt.Candidate> monsters)
        => BestMonster(now, walk, meCell, me, monsters, out _);

    private Goal BestMonster(DateTime now, IReadOnlyDictionary<uint, double> walk, uint meCell, OutdoorHunt.Vec me, IReadOnlyList<OutdoorHunt.Candidate> monsters,
                             out int bestPri)
    {
        Goal best = Goal.Nothing;
        bestPri = int.MinValue;
        double bestWalk = double.MaxValue;
        foreach (var m in monsters)
        {
            if ((m.Cell >> 16) != Landblock || (m.Cell & 0xFFFF) < 0x0100 || Skipped(m.Id, now)) continue;
            double w = WalkYd(walk, meCell, me, m);
            if (w == double.MaxValue) continue;
            if (m.Priority > bestPri || (m.Priority == bestPri && w < bestWalk))
            {
                bestPri = m.Priority;
                bestWalk = w;
                best = new Goal(GoalKind.Monster, m.Id, m.Cell, m.Pos.X, m.Pos.Y, m.Pos.Z, m.Name, WalkYd: w);
            }
        }
        return best;
    }

    /// <summary>Where a monster was last seen (dropped by the client out of sight): the highest Priority, then the shortest walk.</summary>
    private Goal BestRemembered(DateTime now, IReadOnlyDictionary<uint, double> walk, uint meCell, OutdoorHunt.Vec me, out int bestPri)
    {
        Goal best = Goal.Nothing;
        bestPri = int.MinValue;
        double bestWalk = double.MaxValue;
        foreach (var s in _sightings.Values)
        {
            if (s.Live || Skipped(s.Id, now)) continue;
            double w = s.Cell == meCell ? Flat(me.X, me.Y, s.X, s.Y) : walk.TryGetValue(s.Cell, out double d) ? d : double.MaxValue;
            if (w == double.MaxValue) continue;
            if (s.Priority > bestPri || (s.Priority == bestPri && w < bestWalk))
            {
                bestPri = s.Priority;
                bestWalk = w;
                best = new Goal(GoalKind.LastSeen, s.Id, s.Cell, s.X, s.Y, s.Z, s.Name, WalkYd: w,
                                Why: $"last seen {(now - s.At).TotalSeconds:0} s ago, {w:0} yd on foot");
            }
        }
        return best;
    }

    /// <summary>The next goal, from nothing (see the class summary).</summary>
    private Decision Choose(DateTime now, Dictionary<uint, DungeonNavNode> graph, IReadOnlyDictionary<uint, double> walk,
                            uint meCell, OutdoorHunt.Vec me, IReadOnlyList<OutdoorHunt.Candidate> monsters)
    {
        _arrivedAt = DateTime.MinValue;
        // A monster the client knows, or where one was last seen: the remembered one first only when it is the higher
        // Priority, or its walk shorter by more than SwitchShorterYd (it may not be there any more).
        var m = BestMonster(now, walk, meCell, me, monsters, out int mPri);
        var r = BestRemembered(now, walk, meCell, me, out int rPri);
        bool remembered = r.Kind == GoalKind.LastSeen
                          && (m.Kind != GoalKind.Monster || rPri > mPri || (rPri == mPri && r.WalkYd + SwitchShorterYd < m.WalkYd));
        if (remembered) return WalkTo(now, r);
        if (m.Kind == GoalKind.Monster) return WalkTo(now, m with { Why = $"{m.WalkYd:0} yd on foot" });

        var look = BestLookout(now, graph, walk, meCell);
        var round = BestHaunt(now, walk, meCell, out double waitSec, out double roundRate);
        if (round.Kind == GoalKind.Haunt)
        {
            // The rounds. Time to spare before the next haunt is back: what hasn't been seen yet first, then the cells
            // seen longest ago. No time to spare: a look-out only when it is worth more than the haunt.
            bool spare = waitSec > SpareForLookSec;
            if (look.Kind != GoalKind.Look && spare && Relook(now, ColdRelookSec, counted: false))
                look = BestLookout(now, graph, walk, meCell);
            if (look.Kind == GoalKind.Look && (spare || LookRate(look) > roundRate)) return WalkTo(now, look);
            // Standing at it already (waiting for it): no walk laid.
            if (Current.Kind == GoalKind.Haunt && Current.Cell == round.Cell && Arrived(me, round)) { Done = false; return new Decision(Act.Keep, Current); }
            return WalkTo(now, round);
        }
        if (look.Kind == GoalKind.Look) return WalkTo(now, look);
        // Every cell it can walk to looked at: the ones seen longest ago again, a few times a run.
        // (The rounds with nothing due anywhere, no monster found yet or none it can walk to: as often as the cells
        // get that old, not MaxRelooks times. It is a patrol: it doesn't stop.)
        if ((Rounds || Relooks < MaxRelooks) && Relook(now, RelookAfterSec, counted: !Rounds))
        {
            look = BestLookout(now, graph, walk, meCell);
            if (look.Kind == GoalKind.Look) return WalkTo(now, look);
        }

        Current = Goal.Nothing;
        if (!Done) Say($"nothing left to go to: {_seenAt.Count} cell(s) seen{(Relooks > 0 ? $", looked again {Relooks} time(s)" : "")}");
        Done = true;
        return new Decision(Act.Idle, Goal.Nothing);
    }

    private Goal BestLookout(DateTime now, Dictionary<uint, DungeonNavNode> graph, IReadOnlyDictionary<uint, double> walk, uint meCell)
    {
        Goal best = Goal.Nothing;
        double bestScore = 0;
        foreach (var (cell, w) in walk)
        {
            if (cell == meCell || CellSkipped(cell, now) || !graph.TryGetValue(cell, out var n)) continue;
            int gain = Gain(graph, cell);
            if (gain == 0) continue;
            double score = gain / (1 + WalkEff(cell, w) / LookFarYd);
            if (score > bestScore || (score == bestScore && w < best.WalkYd))
            {
                bestScore = score;
                var (x, y) = Middle(n);
                best = new Goal(GoalKind.Look, 0, cell, x, y, n.Z, Gain: gain, WalkYd: w, Why: $"{gain} cell(s) not seen yet from there, {w:0} yd on foot");
            }
        }
        return best;
    }

    /// <summary>Cells seen <paramref name="afterSec"/> ago or more count as not seen again. False: none were.
    /// <paramref name="counted"/>: one of the <see cref="MaxRelooks"/> (the rounds' looks with time to spare aren't).</summary>
    private bool Relook(DateTime now, double afterSec, bool counted)
    {
        var old = _seenAt.Where(kv => (now - kv.Value).TotalSeconds >= afterSec).Select(kv => kv.Key).ToList();
        if (old.Count == 0) return false;
        foreach (uint c in old) _seenAt.Remove(c);
        _skipCell.Clear();
        if (counted) Relooks++;
        Say(!counted
            ? $"looking again while nothing is due back: {old.Count} cell(s) seen {afterSec / 60:0} min ago or more"
            : $"looking again: {old.Count} cell(s) seen {afterSec / 60:0} min ago or more (time {Relooks} of {MaxRelooks})");
        return true;
    }

    private Decision WalkTo(DateTime now, Goal g, bool replan = false)
    {
        bool same = Current.Kind == g.Kind && Current.Id == g.Id && Current.Cell == g.Cell;
        Current = g;
        Done = false;
        _walkedAt = now;
        _walkedTo = (g.X, g.Y, g.Z);
        if (!replan && !same) Say($"→ {Describe(g)}{(g.Why.Length > 0 ? " (" + g.Why + ")" : "")}");
        return new Decision(Act.Walk, g, replan);
    }

    /// <summary>
    /// What only a jump down reaches, for when nothing else is left: the monsters (and last-seen spots) whose cells
    /// aren't on foot, nearest in a straight line first, then the cells that would show the most new ones. The plugin
    /// tries the jumps (DungeonPathfinder.FindPathWithJumps) in this order and goes by the first that gets there.
    /// </summary>
    public List<Goal> Beyond(DateTime now, Dictionary<uint, DungeonNavNode> graph, IReadOnlyDictionary<uint, double> walk,
                             OutdoorHunt.Vec me, IReadOnlyList<OutdoorHunt.Candidate> monsters, int max = 8)
    {
        var list = new List<Goal>();
        foreach (var m in monsters.OrderBy(m => Flat(me.X, me.Y, m.Pos.X, m.Pos.Y)))
        {
            if ((m.Cell >> 16) != Landblock || walk.ContainsKey(m.Cell) || Skipped(m.Id, now) || !graph.ContainsKey(m.Cell)) continue;
            list.Add(new Goal(GoalKind.Jump, m.Id, m.Cell, m.Pos.X, m.Pos.Y, m.Pos.Z, m.Name, Why: "a monster only a jump down reaches"));
        }
        foreach (var s in _sightings.Values.Where(s => !s.Live && !walk.ContainsKey(s.Cell) && graph.ContainsKey(s.Cell)))
            list.Add(new Goal(GoalKind.Jump, s.Id, s.Cell, s.X, s.Y, s.Z, s.Name, Why: "last seen where only a jump down reaches"));
        var looks = new List<Goal>();
        foreach (var (cell, n) in graph)
        {
            if (walk.ContainsKey(cell) || CellSkipped(cell, now)) continue;
            int gain = Gain(graph, cell);
            if (gain == 0) continue;
            var (x, y) = Middle(n);
            looks.Add(new Goal(GoalKind.Jump, 0, cell, x, y, n.Z, Gain: gain, Why: $"{gain} cell(s) not seen yet, only a jump down away"));
        }
        list.AddRange(looks.OrderByDescending(g => g.Gain).ThenBy(g => Flat(me.X, me.Y, g.X, g.Y)));
        return list.Take(max).ToList();
    }

    /// <summary>A jump down was laid to <paramref name="g"/> (one of <see cref="Beyond"/>).</summary>
    public Decision JumpTo(DateTime now, Goal g) => WalkTo(now, g with { Kind = GoalKind.Jump });

    internal static string Describe(Goal g) => g.Kind switch
    {
        GoalKind.Monster  => $"'{g.Name}' 0x{(uint)g.Id:X8} in {g.Cell:X8}",
        GoalKind.LastSeen => $"where '{g.Name}' 0x{(uint)g.Id:X8} was last seen, {g.Cell:X8}",
        GoalKind.Look     => $"a look from {g.Cell:X8}",
        GoalKind.Haunt    => $"where '{g.Name}' is found, {g.Cell:X8}",
        GoalKind.Jump     => g.Id != 0 ? $"'{g.Name}' 0x{(uint)g.Id:X8} in {g.Cell:X8} by a jump down" : $"{g.Cell:X8} by a jump down",
        _                 => "nothing",
    };
}
