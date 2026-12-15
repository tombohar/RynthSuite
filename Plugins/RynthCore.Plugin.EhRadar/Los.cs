// Line of sight from the game's own map files (client_cell_1.dat, client_portal.dat), the same data the client
// uses for its walls: dungeon and building cells (walls, floors, ceilings), the solid objects standing in them,
// building shells, outdoor objects, the scenery (trees, rocks) and the ground; objects without solid polygons by
// their collision cylinders and spheres, as the server does. Missiles are checked along their arc (LosArc). A closed door blocks the doorway it stands in.
// SD 2026-12-03: "missile characters cannot shoot at walls and floors and doors and ceilings or through other
// solid objects". Pure (no Decal): tools/los-tests runs it against the real files. File layouts follow
// ACE.DatLoader (DatDatabase, EnvCell, Environment/CellStruct, GfxObj, SetupModel, LandblockInfo, CellLandblock).
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace EmpyreanHand
{
    /// <summary>A little-endian reader over one dat file's bytes.</summary>
    internal sealed class LosRd
    {
        public readonly byte[] B; public int P;
        public LosRd(byte[] b) { B = b; }
        public byte U8() { return B[P++]; }
        public ushort U16() { ushort v = BitConverter.ToUInt16(B, P); P += 2; return v; }
        public uint U32() { uint v = BitConverter.ToUInt32(B, P); P += 4; return v; }
        public int I32() { int v = BitConverter.ToInt32(B, P); P += 4; return v; }
        public float F32() { float v = BitConverter.ToSingle(B, P); P += 4; return v; }
        public void Skip(long n) { if (n < 0 || P + n > B.Length) throw new EndOfStreamException(); P += (int)n; }
        public void Align() { int d = P % 4; if (d != 0) Skip(4 - d); }
        /// <summary>1, 2 or 4 bytes (ACE ReadCompressedUInt32).</summary>
        public uint Packed()
        {
            int b0 = U8();
            if ((b0 & 0x80) == 0) return (uint)b0;
            int b1 = U8();
            if ((b0 & 0x40) == 0) return (uint)(((b0 & 0x7F) << 8) | b1);
            int s = U16();
            return (uint)(((((b0 & 0x3F) << 8) | b1) << 16) | s);
        }
    }

    /// <summary>One of the client's dat files: a B-tree of file ids over chained blocks. Opened shared, read only.</summary>
    internal sealed class LosDat : IDisposable
    {
        private readonly FileStream _fs; private readonly int _block; private readonly uint _root;
        private readonly Dictionary<uint, uint[]> _nodes = new Dictionary<uint, uint[]>();
        private const int NodeUints = 62 + 1 + 61 * 6;

        public LosDat(string path)
        {
            _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var h = new byte[36];
            _fs.Position = 0x140;
            if (_fs.Read(h, 0, 36) != 36) throw new InvalidDataException("dat header");
            _block = BitConverter.ToInt32(h, 4);
            _root = BitConverter.ToUInt32(h, 32);
            if (_block < 64 || _block > 65536 || _root == 0) throw new InvalidDataException("dat header");
        }

        public void Dispose() { try { _fs.Dispose(); } catch { } }

        /// <summary>The file's bytes, or null if the dat has no such id.</summary>
        public byte[] Read(uint id)
        {
            lock (_fs)
            {
                uint at = _root;
                for (int depth = 0; depth < 32 && at != 0; depth++)
                {
                    uint[] n = Node(at);
                    int count = (int)n[62], i = 0;
                    if (count < 0 || count > 61) throw new InvalidDataException("dat node");
                    while (i < count && n[63 + i * 6 + 1] < id) i++;
                    if (i < count && n[63 + i * 6 + 1] == id) return Chain(n[63 + i * 6 + 2], (int)n[63 + i * 6 + 3]);
                    if (n[0] == 0) return null;   // a leaf
                    at = n[i];
                }
                return null;
            }
        }

        private uint[] Node(uint at)
        {
            uint[] n;
            if (_nodes.TryGetValue(at, out n)) return n;
            byte[] raw = Chain(at, NodeUints * 4);
            n = new uint[NodeUints];
            Buffer.BlockCopy(raw, 0, n, 0, raw.Length);
            _nodes[at] = n;
            return n;
        }

        // each block starts with the offset of the next one
        private byte[] Chain(uint at, int size)
        {
            if (size < 0 || size > 64 * 1024 * 1024) throw new InvalidDataException("dat size");
            var buf = new byte[size]; var next = new byte[4]; int done = 0;
            while (done < size)
            {
                if (at == 0) throw new InvalidDataException("dat chain");
                _fs.Position = at;
                if (_fs.Read(next, 0, 4) != 4) throw new EndOfStreamException();
                int want = Math.Min(size - done, _block - 4), got = 0;
                while (got < want)
                {
                    int r = _fs.Read(buf, done + got, want - got);
                    if (r <= 0) throw new EndOfStreamException();
                    got += r;
                }
                done += want;
                at = BitConverter.ToUInt32(next, 0);
            }
            return buf;
        }
    }

    /// <summary>A position and rotation (quaternion), as the dats store them.</summary>
    internal struct LosFrame
    {
        public float X, Y, Z, W, QX, QY, QZ;
        public static LosFrame Read(LosRd r)
        {
            LosFrame f;
            f.X = r.F32(); f.Y = r.F32(); f.Z = r.F32();
            f.W = r.F32(); f.QX = r.F32(); f.QY = r.F32(); f.QZ = r.F32();
            return f;
        }
        public void Apply(ref float x, ref float y, ref float z)
        {
            // v + 2w(q x v) + 2 q x (q x v)
            float tx = 2 * (QY * z - QZ * y), ty = 2 * (QZ * x - QX * z), tz = 2 * (QX * y - QY * x);
            float nx = x + W * tx + (QY * tz - QZ * ty), ny = y + W * ty + (QZ * tx - QX * tz), nz = z + W * tz + (QX * ty - QY * tx);
            x = nx + X; y = ny + Y; z = nz + Z;
        }
    }

    /// <summary>A model in its own space: solid triangles (9 floats each) and, for a cell shape, its polygons by id
    /// (the doorways between cells are among them).</summary>
    internal sealed class LosMesh
    {
        public float[] T = new float[0];
        public Dictionary<ushort, float[]> Polys;   // cell shapes only: polygon id -> its triangles
    }

    /// <summary>A piece of a landblock in landblock coordinates: triangles and their bounding box.</summary>
    internal sealed class LosChunk
    {
        public const byte Cell = 0, Object = 1, Building = 2, Ground = 3, Doorway = 4, OutdoorObject = 5, Scenery = 6;
        public float[] T; public byte Kind; public uint Id;
        public float MinX, MinY, MinZ, MaxX, MaxY, MaxZ;

        public LosChunk(float[] t, byte kind, uint id)
        {
            T = t; Kind = kind; Id = id;
            MinX = MinY = MinZ = float.MaxValue; MaxX = MaxY = MaxZ = float.MinValue;
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                if (t[i] < MinX) MinX = t[i]; if (t[i] > MaxX) MaxX = t[i];
                if (t[i + 1] < MinY) MinY = t[i + 1]; if (t[i + 1] > MaxY) MaxY = t[i + 1];
                if (t[i + 2] < MinZ) MinZ = t[i + 2]; if (t[i + 2] > MaxZ) MaxZ = t[i + 2];
            }
        }

        public string What()
        {
            switch (Kind)
            {
                case Cell: return "wall or floor (cell " + Id.ToString("X8") + ")";
                case Object: case OutdoorObject: return "object " + Id.ToString("X8");
                case Building: return "building " + Id.ToString("X8");
                case Scenery: return "tree or rock " + Id.ToString("X8");
                case Ground: return "the ground";
                default: return "closed door (cell " + Id.ToString("X8") + ")";
            }
        }
    }

    /// <summary>The solid geometry of one landblock (192 m square, or a dungeon), in landblock coordinates.</summary>
    internal sealed class LosBlock
    {
        public int Landblock;
        public LosChunk[] Solid = new LosChunk[0];
        public LosChunk[] Doorways = new LosChunk[0];
        public int Cells, Failed;   // cells read; pieces that could not be read (left out: sight passes through them)

        /// <summary>How thick the checked path is (a missile is not a point), how far short of the target it stops, and
        /// how far under the ground it may dip (the slopes the two ends stand on).</summary>
        public const double Thick = 0.15, EndSlack = 0.25, GroundSlack = 0.5;

        /// <summary>Is anything solid on the straight path a -> b (landblock coordinates)? <paramref name="outdoors"/>:
        /// an end is outside (the ground, building shells and outdoor objects count then; between two indoor points
        /// only cells and what stands in them do: a dungeon and the land of its landblock are separate spaces).
        /// <paramref name="doors"/>: x,y,z of each closed door near the path. <paramref name="hit"/> names what is in the way.</summary>
        public bool Blocked(double ax, double ay, double az, double bx, double by, double bz, bool outdoors, double[] doors, out LosChunk hit)
        {
            return Blocked(new[] { ax, ay, az, bx, by, bz }, outdoors, doors, out hit);
        }

        /// <summary>As above for a path of straight pieces through <paramref name="pts"/> (x,y,z each): a missile's arc.
        /// Only the last piece stops short of the target.</summary>
        public bool Blocked(double[] pts, bool outdoors, double[] doors, out LosChunk hit)
        {
            hit = null;
            DoorShape[] shut = null;
            if (doors != null && doors.Length >= 3)
            {
                shut = new DoorShape[doors.Length / 3];
                for (int d = 0; d < shut.Length; d++) shut[d] = Door(doors[d * 3], doors[d * 3 + 1], doors[d * 3 + 2]);
            }
            for (int i = 0; i + 5 < pts.Length; i += 3)
                if (Piece(pts[i], pts[i + 1], pts[i + 2], pts[i + 3], pts[i + 4], pts[i + 5], i + 6 >= pts.Length, outdoors, shut, out hit)) return true;
            return false;
        }

        private bool Piece(double ax, double ay, double az, double bx, double by, double bz, bool last, bool outdoors, DoorShape[] shut, out LosChunk hit)
        {
            hit = null;
            double dx = bx - ax, dy = by - ay, dz = bz - az, len = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (last && len < 0.5) return false;
            if (len < 1e-6) return false;
            // two unit vectors across the path
            double ux, uy, uz, wx, wy, wz;
            if (Math.Abs(dz) > 0.99 * len) { ux = 1; uy = 0; uz = 0; }
            else { double h = Math.Sqrt(dx * dx + dy * dy); ux = dy / h; uy = -dx / h; uz = 0; }
            wx = (dy * uz - dz * uy) / len; wy = (dz * ux - dx * uz) / len; wz = (dx * uy - dy * ux) / len;
            double tMax = last ? 1 - EndSlack / len : 1;
            double t;
            for (int k = 0; k < 5; k++)
            {
                double ox = 0, oy = 0, oz = 0;
                if (k == 1) { ox = ux; oy = uy; oz = uz; } else if (k == 2) { ox = -ux; oy = -uy; oz = -uz; }
                else if (k == 3) { ox = wx; oy = wy; oz = wz; } else if (k == 4) { ox = -wx; oy = -wy; oz = -wz; }
                ox *= Thick; oy *= Thick; oz *= Thick;
                double sx = ax + ox, sy = ay + oy, sz = az + oz, ex = bx + ox, ey = by + oy, ez = bz + oz;
                if (Ray(Solid, outdoors, sx, sy, sz, ex, ey, ez, tMax, false, out t, out hit)) return true;
                if (shut == null) continue;
                foreach (DoorShape door in shut)
                {
                    if (door.Ways != null) { if (Ray(door.Ways, true, sx, sy, sz, ex, ey, ez, tMax, false, out t, out hit)) return true; }
                    else if (door.Crosses(sx, sy, sz, ex, ey, ez, tMax)) { hit = new LosChunk(new float[0], LosChunk.Doorway, 0); return true; }
                }
            }
            return false;
        }

        /// <summary>The nearest solid along a single thin line s -> e (indoor kinds only): where (0..1) and what.</summary>
        public bool FirstHit(double sx, double sy, double sz, double ex, double ey, double ez, out double t, out LosChunk hit)
        {
            return Ray(Solid, false, sx, sy, sz, ex, ey, ez, 1, true, out t, out hit);
        }

        // ----- closed doors -----

        /// <summary>What a closed door shuts: the doorway polygons it stands in, or (a door standing in the middle
        /// of a cell) the line from wall to wall through it.</summary>
        private sealed class DoorShape
        {
            public LosChunk[] Ways;
            public double AX, AY, BX, BY, Z;

            public bool Crosses(double sx, double sy, double sz, double ex, double ey, double ez, double tMax)
            {
                double rx = ex - sx, ry = ey - sy, qx = BX - AX, qy = BY - AY, den = rx * qy - ry * qx;
                if (den > -1e-9 && den < 1e-9) return false;
                double t = ((AX - sx) * qy - (AY - sy) * qx) / den, u = ((AX - sx) * ry - (AY - sy) * rx) / den;
                if (t <= 0 || t >= tMax || u < 0 || u > 1) return false;
                double z = sz + t * (ez - sz);
                return z > Z - 0.3 && z < Z + 4.0;
            }
        }

        private readonly Dictionary<string, DoorShape> _doors = new Dictionary<string, DoorShape>();

        private DoorShape Door(double px, double py, double pz)
        {
            string key = ((int)Math.Round(px * 10)) + "," + ((int)Math.Round(py * 10)) + "," + ((int)Math.Round(pz * 10));
            DoorShape s;
            if (_doors.TryGetValue(key, out s)) return s;
            s = new DoorShape(); s.Z = pz;
            _doors[key] = s;
            // the nearest doorway polygons within reach of the door (both cells' sides of the same opening)
            double mz = pz + 1.2, best = double.MaxValue; var near = new List<KeyValuePair<LosChunk, double>>();
            foreach (LosChunk c in Doorways)
            {
                if (px < c.MinX - 1.5 || px > c.MaxX + 1.5 || py < c.MinY - 1.5 || py > c.MaxY + 1.5 || mz < c.MinZ - 1.5 || mz > c.MaxZ + 1.5) continue;
                if (c.MaxZ - c.MinZ < 1.0) continue;   // an opening in a floor or ceiling is not a door's
                double m = double.MaxValue;
                for (int i = 0; i + 8 < c.T.Length; i += 9) { double q = PointTri2(px, py, mz, c.T, i); if (q < m) m = q; }
                m = Math.Sqrt(m);
                if (m > 1.5) continue;
                near.Add(new KeyValuePair<LosChunk, double>(c, m));
                if (m < best) best = m;
            }
            var ways = new List<LosChunk>();
            foreach (var kv in near) if (kv.Value <= best + 0.3) ways.Add(kv.Key);
            if (ways.Count > 0)
            {
                // v0.5.345: the leaf stands where the door is, not always in the opening: in the bomber's crystal dungeon
                // (00C7) the doors sit 1.4 m back from it, and standing in that gap a shot looked clear through the
                // shut door. Each doorway polygon is moved along its own normal onto the door's spot.
                for (int w = 0; w < ways.Count; w++)
                {
                    float[] t = ways[w].T;
                    double e1x = t[3] - t[0], e1y = t[4] - t[1], e1z = t[5] - t[2], e2x = t[6] - t[0], e2y = t[7] - t[1], e2z = t[8] - t[2];
                    double nx = e1y * e2z - e1z * e2y, ny = e1z * e2x - e1x * e2z, nz = e1x * e2y - e1y * e2x, nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (nl < 1e-9) continue;
                    nx /= nl; ny /= nl; nz /= nl;
                    double off = (px - t[0]) * nx + (py - t[1]) * ny + (pz - t[2]) * nz;
                    if (Math.Abs(off) < 0.05) continue;
                    var moved = new float[t.Length];
                    for (int i = 0; i + 2 < t.Length; i += 3) { moved[i] = (float)(t[i] + nx * off); moved[i + 1] = (float)(t[i + 1] + ny * off); moved[i + 2] = (float)(t[i + 2] + nz * off); }
                    ways[w] = new LosChunk(moved, ways[w].Kind, ways[w].Id);
                }
                s.Ways = ways.ToArray(); return s;
            }
            // none: the door stands mid-cell (a corridor piece). It spans the corridor the short way: the direction
            // with the least room between the walls either side of it.
            double bestW = double.MaxValue, bl = 0, br = 0, bdx = 1, bdy = 0;
            for (int a = 0; a < 180; a += 15)
            {
                double dx = Math.Cos(a * Math.PI / 180), dy = Math.Sin(a * Math.PI / 180), tl, tr; LosChunk h;
                if (!Ray(Solid, true, px, py, mz, px + dx * 6, py + dy * 6, mz, 1, true, out tr, out h)) tr = 1;
                if (!Ray(Solid, true, px, py, mz, px - dx * 6, py - dy * 6, mz, 1, true, out tl, out h)) tl = 1;
                if (tl + tr < bestW) { bestW = tl + tr; bl = tl * 6; br = tr * 6; bdx = dx; bdy = dy; }
            }
            if (bestW >= 1.9) { bl = br = 0.9; }   // no walls near: just the door's own width
            s.AX = px - bdx * (bl + 0.2); s.AY = py - bdy * (bl + 0.2); s.BX = px + bdx * (br + 0.2); s.BY = py + bdy * (br + 0.2);
            return s;
        }

        // first hit (or, with nearest, the closest one) of the path s -> e before tMax; t = where along it
        private static bool Ray(LosChunk[] chunks, bool outdoors, double sx, double sy, double sz, double ex, double ey, double ez, double tMax, bool nearest, out double tHit, out LosChunk hit)
        {
            hit = null; tHit = tMax;
            double minX = Math.Min(sx, ex), maxX = Math.Max(sx, ex), minY = Math.Min(sy, ey), maxY = Math.Max(sy, ey), minZ = Math.Min(sz, ez), maxZ = Math.Max(sz, ez);
            foreach (LosChunk c in chunks)
            {
                if (maxX < c.MinX || minX > c.MaxX || maxY < c.MinY || minY > c.MaxY || maxZ + GroundSlack < c.MinZ || minZ > c.MaxZ) continue;
                if (!outdoors && c.Kind != LosChunk.Cell && c.Kind != LosChunk.Object && c.Kind != LosChunk.Doorway) continue;
                double lift = c.Kind == LosChunk.Ground ? GroundSlack : 0;
                if (!Triangles(c.T, sx, sy, sz + lift, ex, ey, ez + lift, nearest, ref tHit)) continue;
                hit = c;
                if (!nearest) return true;
            }
            return hit != null;
        }

        // Moller-Trumbore against each triangle, both faces; lowers tHit to the first (or nearest) hit before it
        private static bool Triangles(float[] t, double sx, double sy, double sz, double ex, double ey, double ez, bool nearest, ref double tHit)
        {
            bool any = false;
            double dx = ex - sx, dy = ey - sy, dz = ez - sz;
            for (int i = 0; i + 8 < t.Length; i += 9)
            {
                double e1x = t[i + 3] - t[i], e1y = t[i + 4] - t[i + 1], e1z = t[i + 5] - t[i + 2];
                double e2x = t[i + 6] - t[i], e2y = t[i + 7] - t[i + 1], e2z = t[i + 8] - t[i + 2];
                double px = dy * e2z - dz * e2y, py = dz * e2x - dx * e2z, pz = dx * e2y - dy * e2x;
                double det = e1x * px + e1y * py + e1z * pz;
                if (det > -1e-9 && det < 1e-9) continue;
                double inv = 1 / det, tx = sx - t[i], ty = sy - t[i + 1], tz = sz - t[i + 2];
                double u = (tx * px + ty * py + tz * pz) * inv;
                if (u < 0 || u > 1) continue;
                double qx = ty * e1z - tz * e1y, qy = tz * e1x - tx * e1z, qz = tx * e1y - ty * e1x;
                double v = (dx * qx + dy * qy + dz * qz) * inv;
                if (v < 0 || u + v > 1) continue;
                double at = (e2x * qx + e2y * qy + e2z * qz) * inv;
                if (at > 0 && at < tHit) { tHit = at; any = true; if (!nearest) return true; }
            }
            return any;
        }

        // squared distance from a point to a triangle (corners and edges sampled; enough to pick the nearest doorway)
        private static double PointTri2(double px, double py, double pz, float[] t, int i)
        {
            double best = double.MaxValue;
            for (int a = 0; a <= 4; a++)
                for (int b = 0; a + b <= 4; b++)
                {
                    double u = a / 4.0, v = b / 4.0, w = 1 - u - v;
                    double x = t[i] * w + t[i + 3] * u + t[i + 6] * v - px, y = t[i + 1] * w + t[i + 4] * u + t[i + 7] * v - py, z = t[i + 2] * w + t[i + 5] * u + t[i + 8] * v - pz;
                    double d = x * x + y * y + z * z;
                    if (d < best) best = d;
                }
            return best;
        }
    }

    /// <summary>Reads landblocks from the dats and keeps the last few. <see cref="Get"/> never waits: a landblock
    /// not read yet is read on a worker thread and null comes back meanwhile (callers then fall back to their
    /// older rules).</summary>
    internal sealed class LosWorld : IDisposable
    {
        private readonly LosDat _cell, _portal;
        private readonly object _lock = new object();
        private readonly Dictionary<int, LosBlock> _blocks = new Dictionary<int, LosBlock>();
        private readonly List<int> _order = new List<int>();
        private readonly HashSet<int> _loading = new HashSet<int>();
        private const int Keep = 9;   // (EhRadar uses its own caches)
        private volatile bool _closed;
        // parsed models (touched only while reading a landblock, under _readLock)
        private readonly object _readLock = new object();
        private readonly Dictionary<uint, Dictionary<uint, LosMesh>> _envs = new Dictionary<uint, Dictionary<uint, LosMesh>>();
        private readonly Dictionary<uint, LosMesh> _models = new Dictionary<uint, LosMesh>();
        private float[] _heights;            // RegionDesc: the land height table
        private uint[][] _terrainScenes;     // RegionDesc: per terrain type, its scene types
        private uint[][] _sceneTypes;        // RegionDesc: per scene type, its scene files
        private bool _regionRead;
        private HashSet<int> _buildingCells;
        private readonly Dictionary<uint, SceneObj[]> _scenes = new Dictionary<uint, SceneObj[]>();
        public string LastError;

        public LosWorld(string cellDat, string portalDat)
        {
            _cell = new LosDat(cellDat);
            try { _portal = new LosDat(portalDat); } catch { _cell.Dispose(); throw; }
        }

        /// <summary>The dats next to the game's exe (null if they aren't there).</summary>
        public static LosWorld Open(string dir)
        {
            try
            {
                string c = Path.Combine(dir, "client_cell_1.dat"), p = Path.Combine(dir, "client_portal.dat");
                if (!File.Exists(c) || !File.Exists(p)) return null;
                return new LosWorld(c, p);
            }
            catch { return null; }
        }

        public void Dispose() { _closed = true; lock (_readLock) { _cell.Dispose(); _portal.Dispose(); } }

        /// <summary>The landblock's geometry if it has been read; else null, and it is read in the background.</summary>
        public LosBlock Get(int landblock)
        {
            landblock &= 0xFFFF;
            lock (_lock)
            {
                LosBlock b;
                if (_blocks.TryGetValue(landblock, out b)) return b;
                if (_closed || !_loading.Add(landblock)) return null;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                LosBlock b = null;
                try { b = Load(landblock); } catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; }
                if (b == null) { b = new LosBlock(); b.Landblock = landblock; b.Failed = 1; }   // unreadable: empty, and not tried again
                lock (_lock)
                {
                    _loading.Remove(landblock);
                    if (_closed) return;
                    _blocks[landblock] = b; _order.Add(landblock);
                    while (_order.Count > Keep) { _blocks.Remove(_order[0]); _order.RemoveAt(0); }
                }
            });
            return null;
        }

        /// <summary>v0.5.334: the indoor cells (low 16 bits) that belong to a landblock's buildings, from its
        /// LandBlockInfo (each building's doorways and the cells they see). Tools: tells a portal in a town building,
        /// which stands at real map coords, from one in a dungeon.</summary>
        public HashSet<int> BuildingCells(int landblock)
        {
            var set = new HashSet<int>();
            lock (_readLock)
            {
                if (_closed) return set;
                byte[] raw = _cell.Read(((uint)(landblock & 0xFFFF) << 16) | 0xFFFE);
                if (raw == null) return set;
                try
                {
                    var r = new LosRd(raw);
                    r.Skip(8);
                    uint objects = r.U32();
                    for (uint i = 0; i < objects; i++) { r.U32(); LosFrame.Read(r); }
                    uint buildings = r.U16(); r.Skip(2);
                    for (uint i = 0; i < buildings; i++)
                    {
                        r.U32(); LosFrame.Read(r); r.Skip(4);
                        uint portals = r.U32();
                        for (uint p = 0; p < portals; p++)
                        {
                            r.U16(); set.Add(r.U16()); r.U16();
                            uint stabs = r.U16();
                            for (uint k = 0; k < stabs; k++) set.Add(r.U16());
                            r.Align();
                        }
                    }
                }
                catch { }
            }
            set.RemoveWhere(c => c < 0x100 || c == 0xFFFF);
            return set;
        }

        /// <summary>Reads a landblock now (tests; the worker).</summary>
        public LosBlock Load(int landblock)
        {
            lock (_readLock)
            {
                if (_closed) return null;
                landblock &= 0xFFFF;
                uint lb = (uint)landblock << 16;
                var b = new LosBlock(); b.Landblock = landblock;
                var solid = new List<LosChunk>(); var doorways = new List<LosChunk>();
                byte[] raw = _cell.Read(lb | 0xFFFE);
                if (raw != null)
                {
                    var r = new LosRd(raw);
                    r.Skip(4);
                    uint cells = r.U32();
                    var buildingCells = new HashSet<int>();
                    try
                    {
                        uint objects = r.U32();
                        for (uint i = 0; i < objects; i++) { uint id = r.U32(); LosFrame f = LosFrame.Read(r); Place(solid, b, id, f, LosChunk.OutdoorObject); }
                        uint buildings = r.U16(); r.Skip(2);
                        for (uint i = 0; i < buildings; i++)
                        {
                            uint id = r.U32(); LosFrame f = LosFrame.Read(r);
                            r.Skip(4);
                            uint portals = r.U32();
                            for (uint p = 0; p < portals; p++) { r.Skip(6); uint stabs = r.U16(); r.Skip(stabs * 2); r.Align(); }
                            Place(solid, b, id, f, LosChunk.Building);
                            if (f.X >= 0 && f.Y >= 0 && f.X < 192 && f.Y < 192) buildingCells.Add((int)(f.X / 24) * 8 + (int)(f.Y / 24));
                        }
                    }
                    catch { b.Failed++; }
                    _buildingCells = buildingCells;
                    if (cells > 0xFE00) cells = 0xFE00;
                    for (uint i = 0; i < cells; i++)
                    {
                        try { Cell(solid, doorways, b, lb | (0x100 + i)); } catch { b.Failed++; }
                    }
                }
                try { Ground(solid, b, lb, raw == null ? new HashSet<int>() : _buildingCells); } catch { b.Failed++; }
                b.Solid = solid.ToArray(); b.Doorways = doorways.ToArray();
                return b;
            }
        }

        private void Cell(List<LosChunk> solid, List<LosChunk> doorways, LosBlock b, uint id)
        {
            byte[] raw = _cell.Read(id);
            if (raw == null) return;
            var r = new LosRd(raw);
            r.Skip(4);
            uint flags = r.U32();
            r.Skip(4);
            int surfaces = r.U8(), portals = r.U8(), stabs = r.U16();
            r.Skip(surfaces * 2);
            uint env = 0x0D000000u | r.U16(); uint shape = r.U16();
            LosFrame f = LosFrame.Read(r);
            b.Cells++;
            LosMesh m = Shape(env, shape);
            if (m == null) { b.Failed++; }
            else if (m.T.Length > 0) solid.Add(new LosChunk(Moved(m.T, f, 1, 1, 1), LosChunk.Cell, id));
            for (int i = 0; i < portals; i++)
            {
                r.Skip(2); ushort poly = r.U16(); r.Skip(4);
                float[] t;
                if (m != null && m.Polys != null && m.Polys.TryGetValue(poly, out t) && t.Length > 0)
                    doorways.Add(new LosChunk(Moved(t, f, 1, 1, 1), LosChunk.Doorway, id));
            }
            r.Skip(stabs * 2);
            if ((flags & 2) != 0)
            {
                uint n = r.U32();
                for (uint i = 0; i < n; i++) { uint oid = r.U32(); LosFrame of = LosFrame.Read(r); Place(solid, b, oid, of, LosChunk.Object); }
            }
        }

        // ----- the dungeon's own layout, for the route maker (v0.5.277, NavMaker) -----

        /// <summary>One dungeon cell: its walkable floor (triangles facing up, landblock frame) and its doorways: the
        /// cell each leads to (full id; 0xFFFF in the low half = out to the land) and the opening's triangles.</summary>
        internal sealed class CellInfo
        {
            public uint Id;
            public float[] Floor = new float[0];
            public readonly List<KeyValuePair<uint, float[]>> Ways = new List<KeyValuePair<uint, float[]>>();
        }

        /// <summary>Every dungeon or building cell of a landblock with its floor and doorways (not cached: the route
        /// maker asks once a route).</summary>
        public List<CellInfo> Cells(int landblock)
        {
            var list = new List<CellInfo>();
            lock (_readLock)
            {
                if (_closed) return list;
                uint lb = (uint)(landblock & 0xFFFF) << 16;
                byte[] info = _cell.Read(lb | 0xFFFE);
                if (info == null || info.Length < 8) return list;
                uint cells = Math.Min(BitConverter.ToUInt32(info, 4), 0xFE00u);
                for (uint i = 0; i < cells; i++)
                {
                    try
                    {
                        uint id = lb | (0x100 + i);
                        byte[] raw = _cell.Read(id);
                        if (raw == null) continue;
                        var r = new LosRd(raw);
                        r.Skip(8);   // id, flags
                        r.Skip(4);
                        int surfaces = r.U8(), portals = r.U8(); r.U16();
                        r.Skip(surfaces * 2);
                        uint env = 0x0D000000u | r.U16(); uint shape = r.U16();
                        LosFrame f = LosFrame.Read(r);
                        LosMesh m = Shape(env, shape);
                        if (m == null) continue;
                        var c = new CellInfo { Id = id };
                        float[] all = Moved(m.T, f, 1, 1, 1);
                        var floor = new List<float>();
                        for (int t = 0; t + 8 < all.Length; t += 9)
                        {
                            double ux = all[t + 3] - all[t], uy = all[t + 4] - all[t + 1], uz = all[t + 5] - all[t + 2];
                            double vx = all[t + 6] - all[t], vy = all[t + 7] - all[t + 1], vz = all[t + 8] - all[t + 2];
                            double nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                            if (len > 1e-6 && nz / len >= FloorUp) for (int k = 0; k < 9; k++) floor.Add(all[t + k]);
                        }
                        c.Floor = floor.ToArray();
                        for (int p = 0; p < portals; p++)
                        {
                            r.Skip(2); ushort poly = r.U16(); ushort other = r.U16(); r.Skip(2);
                            float[] t;
                            if (m.Polys != null && m.Polys.TryGetValue(poly, out t) && t.Length > 0)
                                c.Ways.Add(new KeyValuePair<uint, float[]>(other == 0xFFFF ? lb | 0xFFFF : lb | other, Moved(t, f, 1, 1, 1)));
                        }
                        list.Add(c);
                    }
                    catch { }
                }
            }
            return list;
        }

        /// <summary>The up-part of a walkable floor's normal (ACE's walkable slope, about 48 degrees), with the cell
        /// polygons wound so a floor faces up into the cell.</summary>
        public static double FloorUp = 0.66;

        private void Place(List<LosChunk> solid, LosBlock b, uint id, LosFrame f, byte kind)
        {
            LosMesh m;
            try { m = Model(id); } catch { m = null; }
            if (m == null) { b.Failed++; return; }
            if (m.T.Length > 0) solid.Add(new LosChunk(Moved(m.T, f, 1, 1, 1), kind, id));
        }

        private static float[] Moved(float[] t, LosFrame f, float sx, float sy, float sz)
        {
            var o = new float[t.Length];
            for (int i = 0; i + 2 < t.Length; i += 3)
            {
                float x = t[i] * sx, y = t[i + 1] * sy, z = t[i + 2] * sz;
                f.Apply(ref x, ref y, ref z);
                o[i] = x; o[i + 1] = y; o[i + 2] = z;
            }
            return o;
        }

        // ----- cell shapes (Environment 0x0D......) -----

        private LosMesh Shape(uint env, uint index)
        {
            Dictionary<uint, LosMesh> shapes;
            if (!_envs.TryGetValue(env, out shapes))
            {
                shapes = new Dictionary<uint, LosMesh>();
                _envs[env] = shapes;
                byte[] raw = _portal.Read(env);
                if (raw != null)
                {
                    try { ReadEnvironment(new LosRd(raw), shapes); } catch { }   // the shapes read before a bad one stay
                }
            }
            LosMesh m;
            return shapes.TryGetValue(index, out m) ? m : null;
        }

        /// <summary>Returns true when the whole file was consumed (tests).</summary>
        internal static bool ReadEnvironment(LosRd r, Dictionary<uint, LosMesh> shapes)
        {
            r.Skip(4);
            uint n = r.U32();
            for (uint i = 0; i < n; i++)
            {
                uint key = r.U32();
                shapes[key] = ReadCellStruct(r);
            }
            return r.P == r.B.Length;
        }

        private static LosMesh ReadCellStruct(LosRd r)
        {
            uint polys = r.U32(), physics = r.U32(), portals = r.U32();
            Dictionary<ushort, float[]> verts = Vertices(r);
            var all = new Dictionary<ushort, ushort[]>();
            for (uint i = 0; i < polys; i++) { ushort id = r.U16(); all[id] = Polygon(r); }
            var m = new LosMesh(); m.Polys = new Dictionary<ushort, float[]>();
            for (uint i = 0; i < portals; i++)
            {
                ushort id = r.U16(); ushort[] p;
                if (all.TryGetValue(id, out p)) { var t = new List<float>(); Triangles(t, verts, p); m.Polys[id] = t.ToArray(); }
            }
            r.Align();
            SkipBsp(r, BspCell, 0);
            var tris = new List<float>();
            for (uint i = 0; i < physics; i++) { r.Skip(2); Triangles(tris, verts, Polygon(r)); }
            SkipBsp(r, BspPhysics, 0);
            if (r.U32() != 0) SkipBsp(r, BspDrawing, 0);
            r.Align();
            m.T = tris.ToArray();
            return m;
        }

        private static Dictionary<ushort, float[]> Vertices(LosRd r)
        {
            int type = r.I32(); uint n = r.U32();
            if (type != 1 || n > 65536) throw new InvalidDataException("vertices");
            var d = new Dictionary<ushort, float[]>((int)n);
            for (uint i = 0; i < n; i++)
            {
                ushort id = r.U16(); int uvs = r.U16();
                float x = r.F32(), y = r.F32(), z = r.F32();
                r.Skip(12 + uvs * 8);
                d[id] = new[] { x, y, z };
            }
            return d;
        }

        private static ushort[] Polygon(LosRd r)
        {
            int n = r.U8(), stippling = r.U8(), sides = r.I32();
            r.Skip(4);
            var ids = new ushort[n];
            for (int i = 0; i < n; i++) ids[i] = r.U16();
            if ((stippling & 4) == 0) r.Skip(n);
            if (sides == 2 && (stippling & 8) == 0) r.Skip(n);
            return ids;
        }

        private static void Triangles(List<float> t, Dictionary<ushort, float[]> verts, ushort[] p)
        {
            float[] a, b, c;
            if (p.Length < 3 || !verts.TryGetValue(p[0], out a)) return;
            for (int i = 1; i + 1 < p.Length; i++)
            {
                if (!verts.TryGetValue(p[i], out b) || !verts.TryGetValue(p[i + 1], out c)) continue;
                t.Add(a[0]); t.Add(a[1]); t.Add(a[2]); t.Add(b[0]); t.Add(b[1]); t.Add(b[2]); t.Add(c[0]); t.Add(c[1]); t.Add(c[2]);
            }
        }

        private const int BspDrawing = 0, BspPhysics = 1, BspCell = 2;
        private const uint PORT = 0x504F5254, LEAF = 0x4C454146, BPnn = 0x42506E6E, BPIn = 0x4250496E, BpIN = 0x4270494E,
            BpnN = 0x42706E4E, BPIN = 0x4250494E, BPnN = 0x42506E4E;

        private static void SkipBsp(LosRd r, int kind, int depth)
        {
            if (depth > 1500) throw new InvalidDataException("bsp depth");
            uint tag = r.U32();
            if (tag == LEAF)
            {
                r.Skip(4);
                if (kind == BspPhysics) { r.Skip(4 + 16); uint n = r.U32(); r.Skip((long)n * 2); }
                return;
            }
            r.Skip(16);   // the splitting plane
            if (tag == PORT)
            {
                SkipBsp(r, kind, depth + 1); SkipBsp(r, kind, depth + 1);
                if (kind == BspDrawing) { r.Skip(16); uint np = r.U32(), nq = r.U32(); r.Skip((long)np * 2 + (long)nq * 4); }
                return;
            }
            if (tag == BPnn || tag == BPIn || tag == BpIN || tag == BpnN) SkipBsp(r, kind, depth + 1);
            else if (tag == BPIN || tag == BPnN) { SkipBsp(r, kind, depth + 1); SkipBsp(r, kind, depth + 1); }
            if (kind == BspCell) return;
            r.Skip(16);   // the bounding sphere
            if (kind == BspPhysics) return;
            uint m = r.U32(); r.Skip((long)m * 2);
        }

        // ----- models: a single shape (GfxObj 0x01......) or a setup of several (0x02......) -----

        private LosMesh Model(uint id)
        {
            LosMesh m;
            if (_models.TryGetValue(id, out m)) return m;
            m = null;
            _models[id] = null;   // a model that can't be read is not tried again
            byte[] raw = _portal.Read(id);
            if (raw != null)
            {
                uint type = id >> 24;
                if (type == 1) { m = new LosMesh(); bool whole; m.T = ReadGfxObj(new LosRd(raw), false, out whole); }
                else if (type == 2) m = ReadSetup(new LosRd(raw));
            }
            _models[id] = m;
            return m;
        }

        /// <summary>A GfxObj's solid triangles. <paramref name="all"/>: read to the end and say whether it all fit (tests).</summary>
        internal static float[] ReadGfxObj(LosRd r, bool all, out bool whole)
        {
            whole = false;
            r.Skip(4);
            uint flags = r.U32();
            uint surfaces = r.Packed(); r.Skip((long)surfaces * 4);
            Dictionary<ushort, float[]> verts = Vertices(r);
            var tris = new List<float>();
            if ((flags & 1) != 0)
            {
                uint n = r.Packed();
                for (uint i = 0; i < n; i++) { r.Skip(2); Triangles(tris, verts, Polygon(r)); }
                if (all) SkipBsp(r, BspPhysics, 0);
            }
            if (all)
            {
                r.Skip(12);
                if ((flags & 2) != 0)
                {
                    uint n = r.Packed();
                    for (uint i = 0; i < n; i++) { r.Skip(2); Polygon(r); }
                    SkipBsp(r, BspDrawing, 0);
                }
                if ((flags & 8) != 0) r.Skip(4);
                whole = r.P == r.B.Length;
            }
            return tris.ToArray();
        }

        // the parts in their resting placement (0x65, else 0, as the server's physics does)
        private LosMesh ReadSetup(LosRd r)
        {
            r.Skip(4);
            uint flags = r.U32(); uint n = r.U32();
            if (n > 512) throw new InvalidDataException("setup parts");
            var parts = new uint[n];
            for (uint i = 0; i < n; i++) parts[i] = r.U32();
            if ((flags & 1) != 0) r.Skip((long)n * 4);
            float[] scale = null;
            if ((flags & 2) != 0) { scale = new float[n * 3]; for (int i = 0; i < scale.Length; i++) scale[i] = r.F32(); }
            int holding = r.I32(); r.Skip((long)holding * 36);
            int connect = r.I32(); r.Skip((long)connect * 36);
            int placements = r.I32();
            LosFrame[] rest = null; int restKey = -1; bool hooks = false;
            for (int p = 0; p < placements; p++)
            {
                int key = r.I32();
                var fr = new LosFrame[n];
                for (uint i = 0; i < n; i++) fr[i] = LosFrame.Read(r);
                if (rest == null || key == 0x65 || (key == 0 && restKey != 0x65)) { rest = fr; restKey = key; }
                if (r.U32() != 0) { hooks = true; break; }   // animation hooks follow: can't be skipped, keep what was read
            }
            var m = new LosMesh();
            var tris = new List<float>();
            for (uint i = 0; i < n; i++)
            {
                if (parts[i] >> 24 != 1) continue;
                LosMesh g = Model(parts[i]);
                if (g == null || g.T.Length == 0) continue;
                LosFrame f = rest != null ? rest[i] : Identity;
                float sx = 1, sy = 1, sz = 1;
                if (scale != null) { sx = scale[i * 3]; sy = scale[i * 3 + 1]; sz = scale[i * 3 + 2]; }
                tris.AddRange(Moved(g.T, f, sx, sy, sz));
            }
            // v0.5.276: no part with solid polygons = the server collides with the setup's cylinders, else its spheres
            // (ACE PhysicsObj.FindObjCollisions): trees, rocks, pillars. Each as a solid of triangles. (Idea from
            // RynthSuite, which reads these too; EH stopped reading before them.)
            if (tris.Count == 0 && !hooks)
            {
                uint cyl = r.U32();
                if (cyl > 64) throw new InvalidDataException("setup cylinders");
                for (uint i = 0; i < cyl; i++) { float x = r.F32(), y = r.F32(), z = r.F32(), rad = r.F32(), h = r.F32(); Cylinder(tris, x, y, z, rad, h); }
                uint sph = r.U32();
                if (sph > 64) throw new InvalidDataException("setup spheres");
                for (uint i = 0; i < sph; i++) { float x = r.F32(), y = r.F32(), z = r.F32(), rad = r.F32(); if (cyl == 0) Ball(tris, x, y, z, rad); }
            }
            m.T = tris.ToArray();
            return m;
        }

        // an 8-sided upright prism standing on (x,y,z), closed top and bottom
        internal static void Cylinder(List<float> t, float x, float y, float z, float r, float h)
        {
            if (r <= 0.01f || h <= 0.01f) return;
            const int N = 8;
            for (int i = 0; i < N; i++)
            {
                double a0 = 2 * Math.PI * i / N, a1 = 2 * Math.PI * (i + 1) / N;
                float x0 = x + r * (float)Math.Cos(a0), y0 = y + r * (float)Math.Sin(a0), x1 = x + r * (float)Math.Cos(a1), y1 = y + r * (float)Math.Sin(a1);
                Tri(t, x0, y0, z, x1, y1, z, x1, y1, z + h); Tri(t, x0, y0, z, x1, y1, z + h, x0, y0, z + h);
                Tri(t, x, y, z + h, x0, y0, z + h, x1, y1, z + h); Tri(t, x, y, z, x1, y1, z, x0, y0, z);
            }
        }

        // a sphere as an octahedron (its 6 points on the sphere)
        internal static void Ball(List<float> t, float x, float y, float z, float r)
        {
            if (r <= 0.01f) return;
            float[] px = { r, 0, -r, 0 }, py = { 0, r, 0, -r };
            for (int i = 0; i < 4; i++)
            {
                int j = (i + 1) % 4;
                Tri(t, x + px[i], y + py[i], z, x + px[j], y + py[j], z, x, y, z + r);
                Tri(t, x + px[j], y + py[j], z, x + px[i], y + py[i], z, x, y, z - r);
            }
        }

        private static readonly LosFrame Identity = new LosFrame { W = 1 };

        // ----- how tall a creature is (the server aims a missile at a fraction of its height) -----

        private readonly Dictionary<uint, float> _setupHeight = new Dictionary<uint, float>();
        private readonly HashSet<uint> _heightAsked = new HashSet<uint>();

        /// <summary>A model's height in metres before its scale (a setup, 0x02......), or 0 while not known: read in
        /// the background the first time it is asked for.</summary>
        public float HeightOf(uint setup)
        {
            if (setup >> 24 != 2) return 0;
            lock (_lock)
            {
                float h;
                if (_setupHeight.TryGetValue(setup, out h)) return h;
                if (_closed || !_heightAsked.Add(setup)) return 0;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                float h = 0;
                try
                {
                    lock (_readLock)
                    {
                        byte[] raw = _closed ? null : _portal.Read(setup);
                        if (raw != null) h = ReadSetupHeight(new LosRd(raw));
                    }
                }
                catch { }
                lock (_lock) _setupHeight[setup] = h;
            });
            return 0;
        }

        internal static float ReadSetupHeight(LosRd r)
        {
            r.Skip(4);
            uint flags = r.U32(); uint n = r.U32();
            if (n > 512) throw new InvalidDataException("setup parts");
            r.Skip((long)n * 4);
            if ((flags & 1) != 0) r.Skip((long)n * 4);
            if ((flags & 2) != 0) r.Skip((long)n * 12);
            int holding = r.I32(); r.Skip((long)holding * 36);
            int connect = r.I32(); r.Skip((long)connect * 36);
            int placements = r.I32();
            for (int p = 0; p < placements; p++)
            {
                r.Skip(4 + (long)n * 28);
                if (r.U32() != 0) throw new InvalidDataException("setup hooks");
            }
            uint cyl = r.U32(); r.Skip((long)cyl * 20);
            uint sph = r.U32(); r.Skip((long)sph * 16);
            float h = r.F32();
            return h > 0 && h < 100 ? h : 0;
        }

        // ----- the ground: 8 x 8 squares of 24 m, each cut into two triangles the way the client cuts them -----

        private void Ground(List<LosChunk> solid, LosBlock b, uint lb, HashSet<int> buildingCells)
        {
            byte[] raw = _cell.Read(lb | 0xFFFF);
            if (raw == null || raw.Length < 8 + 162 + 81 || !Region()) return;
            var z = new float[81];
            for (int i = 0; i < 81; i++) z[i] = _heights[raw[8 + 162 + i]];
            uint bx = (lb >> 24) & 0xFF, by = (lb >> 16) & 0xFF;
            var t = new List<float>(64 * 18);
            for (uint x = 0; x < 8; x++)
                for (uint y = 0; y < 8; y++)
                {
                    float x0 = x * 24f, x1 = x0 + 24f, y0 = y * 24f, y1 = y0 + 24f;
                    float sw = z[x * 9 + y], se = z[(x + 1) * 9 + y], nw = z[x * 9 + y + 1], ne = z[(x + 1) * 9 + y + 1];
                    if (SplitSwNe(bx * 8 + x, by * 8 + y))
                    {
                        Tri(t, x0, y0, sw, x1, y0, se, x0, y1, nw); Tri(t, x1, y1, ne, x0, y1, nw, x1, y0, se);
                    }
                    else
                    {
                        Tri(t, x0, y0, sw, x1, y0, se, x1, y1, ne); Tri(t, x0, y0, sw, x1, y1, ne, x0, y1, nw);
                    }
                }
            solid.Add(new LosChunk(t.ToArray(), LosChunk.Ground, lb));
            try { Scenery(solid, b, raw, z, bx, by, buildingCells); } catch { b.Failed++; }
        }

        /// <summary>v0.5.322 (map): a model's solid triangles in its own space (setup 0x02… or gfx 0x01…), as the sight
        /// check uses them; null if it can't be read. Reads the dat: call it off the main thread.</summary>
        public float[] ModelShape(uint id)
        {
            lock (_readLock)
            {
                if (_closed) return null;
                LosMesh m;
                try { m = Model(id); } catch { m = null; }
                return m != null ? m.T : null;
            }
        }

        /// <summary>v0.5.321 (outdoor map): a landblock's 81 land points, x-major (i = x * 9 + y, 24 m apart): the
        /// terrain word (bits 0-1 road, 2-6 terrain type, 11-15 scene type) and the height in metres.</summary>
        public bool Land(int landblock, out ushort[] terrain, out float[] z)
        {
            terrain = null; z = null;
            lock (_readLock)
            {
                if (_closed) return false;
                byte[] raw = _cell.Read(((uint)(landblock & 0xFFFF) << 16) | 0xFFFF);
                if (raw == null || raw.Length < 8 + 162 + 81 || !Region()) return false;
                terrain = new ushort[81]; z = new float[81];
                for (int i = 0; i < 81; i++) { terrain[i] = BitConverter.ToUInt16(raw, 8 + i * 2); z[i] = _heights[raw[8 + 162 + i]]; }
                return true;
            }
        }

        // which way a 24 m land cell is cut into two triangles (the client's own formula)
        private static bool SplitSwNe(uint gx, uint gy)
        {
            unchecked
            {
                uint magicA = gx * 214614067u + 1813693831u, magicB = gx * 1109124029u;
                uint split = gy * magicA - magicB - 1369149221u;
                return split * 2.3283064e-10 < 0.5;
            }
        }

        // the ground's height and the up-part of its slope's normal at (x,y) in the landblock
        private static float GroundAt(float[] z, uint bx, uint by, float x, float y, out float normalZ, out float downhill)
        {
            int cx = Math.Max(0, Math.Min(7, (int)(x / 24))), cy = Math.Max(0, Math.Min(7, (int)(y / 24)));
            float u = x / 24f - cx, v = y / 24f - cy;
            float sw = z[cx * 9 + cy], se = z[(cx + 1) * 9 + cy], nw = z[cx * 9 + cy + 1], ne = z[(cx + 1) * 9 + cy + 1];
            float h, dzdx, dzdy;   // per metre
            if (SplitSwNe(bx * 8 + (uint)cx, by * 8 + (uint)cy))
            {
                if (u + v <= 1) { dzdx = (se - sw) / 24f; dzdy = (nw - sw) / 24f; h = sw + (se - sw) * u + (nw - sw) * v; }
                else { dzdx = (ne - nw) / 24f; dzdy = (ne - se) / 24f; h = ne + (nw - ne) * (1 - u) + (se - ne) * (1 - v); }
            }
            else
            {
                if (u >= v) { dzdx = (se - sw) / 24f; dzdy = (ne - se) / 24f; h = sw + (se - sw) * u + (ne - se) * v; }
                else { dzdx = (ne - nw) / 24f; dzdy = (nw - sw) / 24f; h = sw + (ne - nw) * u + (nw - sw) * v; }
            }
            normalZ = (float)(1 / Math.Sqrt(dzdx * dzdx + dzdy * dzdy + 1));
            // the compass heading of (dz/dx, dz/dy)
            downhill = dzdx * dzdx + dzdy * dzdy < 1e-8 ? 0 : (float)((450 - Math.Atan2(dzdy, dzdx) * 180 / Math.PI) % 360);
            return h;
        }

        // ----- scenery: the trees, rocks and bushes the client places by formula (v0.5.276) -----
        // The formula: Scenery.cs. Here: the objects it names, set on the ground, off roads, buildings and wrong slopes.

        internal struct SceneObj
        {
            public uint Id; public LosFrame Base; public float MinSlope, MaxSlope;
            public SceneItem Rule;
        }

        /// <summary>How many scenery objects the last landblock read placed (tests).</summary>
        public int LastScenery;

        private void Scenery(List<LosChunk> solid, LosBlock b, byte[] raw, float[] z, uint bx, uint by, HashSet<int> buildingCells)
        {
            LastScenery = 0;
            if (_terrainScenes == null || _sceneTypes == null) return;
            var terrain = new ushort[81];
            for (int i = 0; i < 81; i++) terrain[i] = BitConverter.ToUInt16(raw, 8 + i * 2);
            unchecked
            {
                for (uint i = 0; i < 81; i++)
                {
                    uint tt = (uint)(terrain[i] >> 2) & 0x1F, st = (uint)terrain[i] >> 11;
                    if (tt >= _terrainScenes.Length || st >= _terrainScenes[tt].Length) continue;
                    uint info = _terrainScenes[tt][st];
                    if (info >= _sceneTypes.Length) continue;
                    uint[] scenes = _sceneTypes[info];
                    if (scenes.Length == 0) continue;
                    uint cellX = i / 9, cellY = i % 9, gx = cellX + bx * 8, gy = cellY + by * 8;
                    SceneObj[] objs = Scene(scenes[SceneryRules.SceneIndex(gx, gy, scenes.Length)]);
                    for (uint j = 0; j < objs.Length; j++)
                    {
                        SceneObj o = objs[j];
                        float px, py;
                        if (!SceneryRules.Place(ref o.Rule, gx, gy, j, out px, out py)) continue;
                        float lx = cellX * 24f + px, ly = cellY * 24f + py;
                        if (lx < 0 || ly < 0 || lx >= 192 || ly >= 192 || SceneryRules.OnRoad(terrain, lx, ly)) continue;
                        if (buildingCells.Contains((int)(lx / 24) * 8 + (int)(ly / 24))) continue;
                        float nz, down, gz = GroundAt(z, bx, by, lx, ly, out nz, out down);
                        if (nz < o.MinSlope || nz > o.MaxSlope) continue;
                        LosFrame f = o.Base; f.X = lx; f.Y = ly; f.Z = gz;
                        double deg = SceneryRules.Heading(ref o.Rule, gx, gy, j, down);
                        if (!double.IsNaN(deg)) { double a = -deg * Math.PI / 180; f.W = (float)Math.Cos(a / 2); f.QX = 0; f.QY = 0; f.QZ = (float)Math.Sin(a / 2); }
                        float scale = SceneryRules.Scale(ref o.Rule, gx, gy, j);
                        LosMesh m;
                        try { m = Model(o.Id); } catch { m = null; }
                        if (m == null || m.T.Length == 0) continue;
                        solid.Add(new LosChunk(Moved(m.T, f, scale, scale, scale), LosChunk.Scenery, o.Id));
                        LastScenery++;
                    }
                }
            }
        }

        private SceneObj[] Scene(uint id)
        {
            SceneObj[] objs;
            if (_scenes.TryGetValue(id, out objs)) return objs;
            objs = new SceneObj[0];
            byte[] raw = _portal.Read(id);
            if (raw != null)
            {
                var r = new LosRd(raw);
                r.Skip(4);
                uint n = r.U32();
                if (n <= 4096)
                {
                    objs = new SceneObj[n];
                    for (uint i = 0; i < n; i++)
                    {
                        var o = new SceneObj();
                        o.Id = r.U32(); o.Base = LosFrame.Read(r); o.Rule.BaseX = o.Base.X; o.Rule.BaseY = o.Base.Y;
                        o.Rule.Freq = r.F32(); o.Rule.DisplaceX = r.F32(); o.Rule.DisplaceY = r.F32();
                        o.Rule.MinScale = r.F32(); o.Rule.MaxScale = r.F32(); o.Rule.MaxRotation = r.F32(); o.MinSlope = r.F32(); o.MaxSlope = r.F32();
                        o.Rule.Align = r.U32(); r.U32(); o.Rule.WeenieObj = r.U32();
                        objs[i] = o;
                    }
                }
            }
            _scenes[id] = objs;
            return objs;
        }

        /// <summary>RegionDesc (0x13000000), read once: the land height table and the scenery tables (ACE RegionDesc.Unpack;
        /// the sky and sound parts are stepped over). False when even the heights can't be read.</summary>
        private bool Region()
        {
            if (_regionRead) return _heights != null;
            _regionRead = true;
            byte[] region = _portal.Read(0x13000000);
            if (region == null) return false;
            var r = new LosRd(region);
            r.Skip(12); PStr(r);
            r.Skip(32);
            var h = new float[256];
            for (int i = 0; i < 256; i++) h[i] = r.F32();
            _heights = h;
            try
            {
                r.Skip(20); PStr(r);                                                   // GameTime
                uint n = r.U32(); for (uint i = 0; i < n; i++) { r.Skip(8); PStr(r); }   // times of day
                n = r.U32(); for (uint i = 0; i < n; i++) PStr(r);                     // days of the week
                n = r.U32(); for (uint i = 0; i < n; i++) { r.Skip(4); PStr(r); }      // seasons
                uint parts = r.U32();
                if ((parts & 0x10) != 0)                                               // SkyDesc
                {
                    r.Skip(16); r.Align();
                    uint groups = r.U32();
                    for (uint g = 0; g < groups; g++)
                    {
                        r.Skip(4); PStr(r);
                        uint objs = r.U32(); r.Skip((long)objs * 36);
                        uint times = r.U32();
                        for (uint t = 0; t < times; t++) { r.Skip(44); uint rep = r.U32(); r.Skip((long)rep * 24); }
                    }
                }
                if ((parts & 0x01) != 0)                                               // SoundDesc
                {
                    uint stbs = r.U32();
                    for (uint i = 0; i < stbs; i++) { r.Skip(4); uint snd = r.U32(); r.Skip((long)snd * 20); }
                }
                var sceneTypes = new uint[0][];
                if ((parts & 0x02) != 0)                                               // SceneDesc
                {
                    sceneTypes = new uint[r.U32()][];
                    for (int i = 0; i < sceneTypes.Length; i++) { r.Skip(4); sceneTypes[i] = U32s(r); }
                }
                var terrain = new uint[r.U32()][];                                     // TerrainDesc
                for (int i = 0; i < terrain.Length; i++) { PStr(r); r.Skip(4); terrain[i] = U32s(r); }
                _sceneTypes = sceneTypes; _terrainScenes = terrain;
            }
            catch { _sceneTypes = null; _terrainScenes = null; }   // no scenery, the rest stands
            return true;
        }

        private static void PStr(LosRd r) { int n = r.U16(); r.Skip(n); r.Align(); }
        private static uint[] U32s(LosRd r)
        {
            uint n = r.U32();
            if (n > 4096) throw new InvalidDataException("region list");
            var a = new uint[n];
            for (uint i = 0; i < n; i++) a[i] = r.U32();
            return a;
        }

        /// <summary>Tests: the scenery tables' sizes (terrain types, scene types), or 0,0 when not read.</summary>
        public void SceneryTables(out int terrainTypes, out int sceneTypes)
        {
            lock (_readLock) { Region(); }
            terrainTypes = _terrainScenes != null ? _terrainScenes.Length : 0;
            sceneTypes = _sceneTypes != null ? _sceneTypes.Length : 0;
        }

        private static void Tri(List<float> t, float ax, float ay, float az, float bx, float by, float bz, float cx, float cy, float cz)
        {
            t.Add(ax); t.Add(ay); t.Add(az); t.Add(bx); t.Add(by); t.Add(bz); t.Add(cx); t.Add(cy); t.Add(cz);
        }

        // ----- the question combat asks -----

        public const int Clear = 0, BlockedPath = 1, Unknown = 2;

        /// <summary>Is the straight path between two points blocked? Points are in the global frame EH uses
        /// (landblock index x 192 + local), each with its landcell. Unknown = a landblock is still being read, or
        /// the two are more than a landblock apart.</summary>
        public int Check(int cellA, double ax, double ay, double az, int cellB, double bx, double by, double bz, double[] doors, out LosChunk hit)
        {
            return Check(cellA, cellB, new[] { ax, ay, az, bx, by, bz }, doors, out hit);
        }

        /// <summary>As above for a path through <paramref name="pts"/> (x,y,z each, global frame; LosArc.Path makes them),
        /// from the point in <paramref name="cellA"/> to the one in <paramref name="cellB"/>.</summary>
        public int Check(int cellA, int cellB, double[] pts, double[] doors, out LosChunk hit)
        {
            hit = null;
            int la = (cellA >> 16) & 0xFFFF, lbk = (cellB >> 16) & 0xFFFF;
            if (cellA == 0 || cellB == 0) return Unknown;
            if (Math.Abs(((la >> 8) & 0xFF) - ((lbk >> 8) & 0xFF)) > 1 || Math.Abs((la & 0xFF) - (lbk & 0xFF)) > 1) return Unknown;
            LosBlock A = Get(la), B = la == lbk ? A : Get(lbk);
            if (A == null || B == null) return Unknown;
            bool outdoors = (cellA & 0xFFFF) < 0x100 || (cellB & 0xFFFF) < 0x100;
            if (In(A, la, pts, outdoors, doors, out hit)) return BlockedPath;
            if (la != lbk && In(B, lbk, pts, outdoors, doors, out hit)) return BlockedPath;
            return Clear;
        }

        // global x,y,z triples -> this landblock's own frame
        private static double[] Local(double[] g, double ox, double oy)
        {
            if (g == null || g.Length < 3) return null;
            var l = new double[g.Length];
            for (int i = 0; i + 2 < g.Length; i += 3) { l[i] = g[i] - ox; l[i + 1] = g[i + 1] - oy; l[i + 2] = g[i + 2]; }
            return l;
        }

        private static bool In(LosBlock b, int lb, double[] pts, bool outdoors, double[] doors, out LosChunk hit)
        {
            double ox = ((lb >> 8) & 0xFF) * 192.0, oy = (lb & 0xFF) * 192.0;
            return b.Blocked(Local(pts, ox, oy), outdoors, Local(doors, ox, oy), out hit);
        }
    }

    /// <summary>v0.5.275: a missile's flight. The server launches every arrow, bolt, dart and thrown weapon at the weapon's
    /// own speed on the LOW ballistic arc to the aim point, under gravity 9.8 (ACE Creature_Missile.GetProjectileVelocity).
    /// The arc rises above the straight line, more with distance and less with speed: at 20 m/s (bombs) a 30 m throw peaks
    /// 3.3 m over it, enough to hit a dungeon ceiling the line clears. Maths after RynthSuite's MissileBallistics
    /// (MIT): the path is tested as straight pieces about 2.5 m long, raised a further 0.5 m at mid-flight for what the
    /// model can't know exactly (launch height, the projectile's size).</summary>
    internal static class LosArc
    {
        public const double Gravity = 9.8, Clearance = 0.5, IgnoreBelow = 0.15;

        /// <summary>The path from a to b at <paramref name="speed"/> m/s as x,y,z triples (global frame). A plain
        /// straight line when the speed is 0, the arc hardly leaves the line, or the target is out of reach.</summary>
        public static double[] Path(double ax, double ay, double az, double bx, double by, double bz, double speed)
        {
            double tan, k;
            double dx = bx - ax, dy = by - ay, d = Math.Sqrt(dx * dx + dy * dy);
            if (!Solve(d, bz - az, speed, out tan, out k) || RiseAboveLine(d, bz - az, tan, k) < IgnoreBelow)
                return new[] { ax, ay, az, bx, by, bz };
            int n = Math.Max(6, Math.Min(24, (int)Math.Ceiling(d / 2.5)));
            var p = new double[(n + 1) * 3];
            for (int i = 0; i <= n; i++)
            {
                double t = (double)i / n, x = t * d;
                p[i * 3] = ax + dx * t; p[i * 3 + 1] = ay + dy * t;
                p[i * 3 + 2] = az + x * tan - k * x * x + (i > 0 && i < n ? Clearance * 4 * t * (1 - t) : 0);
            }
            p[n * 3 + 2] = bz;
            return p;
        }

        /// <summary>The low arc over <paramref name="d"/> m flat and <paramref name="rise"/> m up: height(x) = x·tan − k·x².
        /// False when out of reach or too short to curve.</summary>
        public static bool Solve(double d, double rise, double speed, out double tan, out double k)
        {
            tan = 0; k = 0;
            if (speed <= 0 || d < 0.05) return false;
            double v2 = speed * speed, disc = v2 * v2 - Gravity * (Gravity * d * d + 2 * rise * v2);
            if (disc < 0) return false;
            tan = (v2 - Math.Sqrt(disc)) / (Gravity * d);
            k = Gravity * (1 + tan * tan) / (2 * v2);
            return true;
        }

        /// <summary>How far the arc rises above the straight line at its highest.</summary>
        public static double RiseAboveLine(double d, double rise, double tan, double k)
        {
            double a = tan - rise / d;
            if (a <= 0 || k <= 0) return 0;
            double x = Math.Min(d, a / (2 * k));
            return a * x - k * x * x;
        }
    }
}
