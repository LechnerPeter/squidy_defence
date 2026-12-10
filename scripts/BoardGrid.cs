using Godot;
using Tilings;
using Tilings.Penrose;
using Tilings.Einstein;

// The tiling packages work in System.Numerics.Vector2; everything the game draws and
// moves uses Godot.Vector2. BoardGrid is where the two meet: its public surface
// (CellToWorld, WorldToCell, Portal) speaks Godot, the tiles it holds speak Numerics.
using NVector2 = System.Numerics.Vector2;
using System;
using System.Collections.Generic;
using System.Linq;

// Which aperiodic tiling a run is played on - picked on the title screen and kept
// on GameManager.Tiling (a loaded grid brings its own - see GridFile).
public enum TilingKind {
	Penrose, // Penrose P3: thin and thick rhombi (see PenroseTiling)
	Hat,     // the "hat" aperiodic monotile, or "einstein" (see HatTiling)
}

public static class TilingKindExtensions {
	// What the game calls each mode, on the title screen and in game.
	public static string DisplayName(this TilingKind tiling) => tiling == TilingKind.Hat ? "Einstein" : "Penrose";
}

// Gameplay-facing wrapper around a generated patch of either tiling (see
// TilingKind) - the tile-based replacement for the old hex MazeGrid. Tiles are
// identified by a stable integer Id (an index into Tiles), not a lattice
// coordinate. Keeps the same logical surface as MazeGrid (IsBlocked/CanPlace/
// Place/Unblock/WouldBlockPath/FindPath[From]/WorldToCell/CellToWorld/Entry/Exit)
// so callers change shape as little as possible - only the coordinate type
// (Vector2I -> int) is different.
public class BoardGrid {
	public TilingKind Tiling { get; }
	public List<BoardTile> Tiles { get; }
	public List<BoardVertex> Vertices { get; private set; }
	public int Entry { get; }
	public int Exit { get; }

	private readonly HashSet<int> _blocked = new HashSet<int>();

	// Hat boards only - see WorldToCell, Portal and SetHatMorph.
	private TileLookup _lookup;
	private Dictionary<(int, int), NVector2> _portals;
	private HatMorph _morph;

	// How far a hat board's tiles have been morphed from the hat toward the turtle
	// (0 to 1 - see SetHatMorph).
	public float HatMorphAmount { get; private set; }

	private BoardGrid(TilingKind tiling, List<BoardTile> tiles, List<BoardVertex> vertices, int entry, int exit) {
		Tiling = tiling;
		Tiles = tiles;
		Vertices = vertices;
		Entry = entry;
		Exit = exit;
		if (tiling == TilingKind.Hat) {
			_morph = new HatMorph(tiles, vertices);
			BuildHatHelpers();
		}
	}

	// Hat boards: reshapes every tile to Tile(a, b) between the hat (0) and the turtle
	// (1) - see HatMorph. Only where tiles sit and what shape they are changes; which
	// tile neighbors which, and so every path, stays exactly the same.
	public void SetHatMorph(float amount) {
		if (_morph == null)
			return;
		HatMorphAmount = Mathf.Clamp(amount, 0.0f, 1.0f);
		_morph.Apply(HatMorphAmount, Tiles, Vertices);
		_lookup = new TileLookup(Tiles);
		_portals = null; // rebuilt when next needed - not on every step of a slider drag
	}

	// A hat board's tile as generated, before any morph (see GridFile).
	public (NVector2[] Corners, NVector2 Center) HatShape(int tileId) =>
		_morph != null ? _morph.HatShape(tileId) : (Tiles[tileId].Corners, Tiles[tileId].Center);

	public static BoardGrid GeneratePenrose(float edgeLength, float radius) {
		// Slice the circular patch off-center from the broader pentagrid
		// pattern instead of from its own perfectly symmetric middle -
		// a random direction each time, at a fixed fraction of the radius so
		// the shift is always clearly visible without ever cutting the
		// slice's far edge outside the pattern this generator can produce.
		float angle = GD.Randf() * Mathf.Tau;
		Vector2 cutoutCenter = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * (radius * 0.6f);
		(List<BoardTile> tiles, List<BoardVertex> vertices) = PenroseTiling.Generate(edgeLength, radius, cutoutCenter.ToNumerics());
		if (OS.IsDebugBuild())
			PenroseTiling.Validate(tiles, vertices);
		(int entry, int exit) = PickEntryExit(tiles);
		return new BoardGrid(TilingKind.Penrose, tiles, vertices, entry, exit);
	}

	// A disc of hats cut from a random spot of a large supertile, at a random angle -
	// see HatTiling.Generate.
	public static BoardGrid GenerateHat(float hatUnit, float radius) {
		List<BoardTile> tiles = HatTiling.Generate(hatUnit, radius, GodotRandom.Instance);
		List<BoardVertex> vertices = BoardTopology.Build(tiles);
		if (OS.IsDebugBuild())
			BoardTopology.Validate(tiles, vertices, nameof(HatTiling));
		(int entry, int exit) = PickEntryExit(tiles);
		return new BoardGrid(TilingKind.Hat, tiles, vertices, entry, exit);
	}

	// A previously exported patch (see GridFile.Load) instead of a freshly
	// generated one - the saved entry/exit are kept as-is rather than
	// re-picked, so the board plays exactly as it did when it was saved.
	public static BoardGrid Load(TilingKind tiling, List<BoardTile> tiles, int entry, int exit) {
		List<BoardVertex> vertices = BuildAdjacency(tiling, tiles);
		if (OS.IsDebugBuild()) {
			if (tiling == TilingKind.Penrose)
				PenroseTiling.Validate(tiles, vertices);
			else
				BoardTopology.Validate(tiles, vertices, nameof(HatTiling));
		}
		return new BoardGrid(tiling, tiles, vertices, entry, exit);
	}

	private static List<BoardVertex> BuildAdjacency(TilingKind tiling, List<BoardTile> tiles) =>
		tiling == TilingKind.Penrose ? PenroseTiling.BuildAdjacency(tiles) : BoardTopology.Build(tiles);

	// Opposite ends of the patch by X, mirroring how the old rectangular
	// grid's entry/exit sat at opposite ends of one row.
	private static (int Entry, int Exit) PickEntryExit(List<BoardTile> tiles) {
		List<int> boundary = BoundaryTileIds(tiles).ToList();
		int entry = boundary.OrderBy(id => tiles[id].Center.X).First();
		int exit = boundary.OrderByDescending(id => tiles[id].Center.X).First();
		return (entry, exit);
	}

	// Recomputes EdgeNeighborIds/VertexIds/Ring from the tiles' current corner
	// positions - needed after any interactive edit that moves tile corners
	// or reassigns which vertex a corner belongs to (Main.RotatePenroseTripletAt),
	// since that edit's own incremental bookkeeping only ever needs to be
	// locally consistent for the one vertex it touched, not globally correct.
	// Cheap enough (a few hundred tiles) to just do in full rather than trust
	// partial patching - see PenroseTiling.BuildAdjacency.
	public void RefreshAdjacency() {
		Vertices = BuildAdjacency(Tiling, Tiles);
		if (Tiling == TilingKind.Hat)
			BuildHatHelpers();
	}

	// Tiles with at least one open (missing-neighbor) edge - the patch's rim,
	// analogous to the old hex grid's top/bottom border rows.
	public IEnumerable<int> BoundaryTileIds() => BoundaryTileIds(Tiles);

	private static IEnumerable<int> BoundaryTileIds(List<BoardTile> tiles) {
		for (int i = 0; i < tiles.Count; i++) {
			if (tiles[i].OpenEdgeCount > 0)
				yield return i;
		}
	}

	public bool IsInBounds(int tileId) => tileId >= 0 && tileId < Tiles.Count;

	public bool IsBlocked(int tileId) => _blocked.Contains(tileId);

	public bool CanPlace(int tileId) {
		if (!IsInBounds(tileId))
			return false;
		if (tileId == Entry || tileId == Exit)
			return false;
		return !IsBlocked(tileId);
	}

	public void Place(int tileId) => _blocked.Add(tileId);

	public void Unblock(int tileId) => _blocked.Remove(tileId);

	public bool WouldBlockPath(int tileId, List<int> extraStarts = null) =>
		WouldBlockPathMulti(new List<int> { tileId }, extraStarts);

	public bool WouldBlockPathMulti(List<int> tileIds, List<int> extraStarts = null) {
		foreach (int id in tileIds)
			_blocked.Add(id);
		bool blocks = FindPath().Count == 0;
		if (!blocks && extraStarts != null) {
			foreach (int start in extraStarts) {
				if (FindPathFrom(start).Count == 0) {
					blocks = true;
					break;
				}
			}
		}
		foreach (int id in tileIds)
			_blocked.Remove(id);
		return blocks;
	}

	public List<int> FindPath(HashSet<int> extraPassable = null) => FindPathFrom(Entry, extraPassable);

	// extraPassable lets a caller treat specific normally-blocked tiles (e.g.
	// water, for a swimming enemy) as walkable for this search only - the
	// grid's real blocked set is untouched. Plain unweighted BFS over each
	// tile's real edge-neighbors, identical in shape to MazeGrid's - only the
	// neighbor source changed (a per-tile list instead of 6 fixed directions).
	public List<int> FindPathFrom(int start, HashSet<int> extraPassable = null) {
		var frontier = new List<int> { start };
		var cameFrom = new Dictionary<int, int> { { start, start } };
		while (frontier.Count > 0) {
			int current = frontier[0];
			frontier.RemoveAt(0);
			if (current == Exit)
				break;
			foreach (int next in Tiles[current].EdgeNeighborIds) {
				bool passable = !IsBlocked(next) || (extraPassable != null && extraPassable.Contains(next));
				if (!passable || cameFrom.ContainsKey(next))
					continue;
				cameFrom[next] = current;
				frontier.Add(next);
			}
		}
		if (!cameFrom.ContainsKey(Exit))
			return new List<int>();
		var result = new List<int>();
		int step = Exit;
		while (step != start) {
			result.Add(step);
			step = cameFrom[step];
		}
		result.Add(start);
		result.Reverse();
		return result;
	}

	public Vector2 CellToWorld(int tileId) => Tiles[tileId].Center.ToGodot();

	// On a hat board, where a step between two neighbors' centers should cross:
	// a point on their shared boundary that the straight walk from either center
	// reaches without leaving that tile. Hats aren't convex, so the direct line
	// between two neighbors' centers cuts across a third tile about 1 step in 9;
	// through the portal, never. Null for tiles that aren't neighbors, and on a
	// Penrose board, whose convex rhombi don't need one.
	public Vector2? Portal(int fromTile, int toTile) {
		if (Tiling != TilingKind.Hat)
			return null;
		_portals ??= BuildPortals(Tiles);
		return _portals.TryGetValue(fromTile < toTile ? (fromTile, toTile) : (toTile, fromTile), out NVector2 portal) ? portal.ToGodot() : null;
	}

	// The tile containing pos - by exact point-in-polygon on a hat board, where
	// the nearest center is often a neighbor's (a hat's brim reaches far from its
	// own center). Otherwise, and for a point on no tile at all, the nearest tile
	// by centroid distance - a plain linear scan, more than fast enough at this
	// tile count (a few hundred) for a per-frame mouse-hover lookup. Neither
	// tiling has a closed-form inverse the way hex's cube rounding gave one.
	// Always returns a tile, even for a point outside the patch entirely (never
	// -1) - callers that care whether a point is actually inside the board use
	// CanPlace/IsInBounds on the result.
	public int WorldToCell(Vector2 pos) {
		if (_lookup != null) {
			int hit = _lookup.TileContaining(pos);
			if (hit >= 0)
				return hit;
		}
		NVector2 target = pos.ToNumerics();
		int best = 0;
		float bestDist = float.PositiveInfinity;
		for (int i = 0; i < Tiles.Count; i++) {
			float d = Tiles[i].Center.DistanceSquaredTo(target);
			if (d < bestDist) {
				bestDist = d;
				best = i;
			}
		}
		return best;
	}

	private void BuildHatHelpers() {
		_lookup = new TileLookup(Tiles);
		_portals = BuildPortals(Tiles);
	}

	// For every pair of edge-neighbors, the candidate point on their shared
	// boundary (each shared edge's midpoint and quarter points) with the shortest
	// walk center-portal-center that stays inside both tiles - which on a real hat
	// board exists for every pair. Should one ever not, the longest shared edge's
	// midpoint stands in.
	private static Dictionary<(int, int), NVector2> BuildPortals(List<BoardTile> tiles) {
		var sharedEdges = new Dictionary<(int, int), List<(NVector2 A, NVector2 B)>>();
		var edgeOwner = new Dictionary<(int, int), int>();
		foreach (BoardTile tile in tiles) {
			int n = tile.Corners.Length;
			for (int i = 0; i < n; i++) {
				int va = tile.CornerVertexIds[i];
				int vb = tile.CornerVertexIds[(i + 1) % n];
				(int, int) edgeKey = va < vb ? (va, vb) : (vb, va);
				if (!edgeOwner.TryGetValue(edgeKey, out int other)) {
					edgeOwner[edgeKey] = tile.Id;
					continue;
				}
				(int, int) pair = other < tile.Id ? (other, tile.Id) : (tile.Id, other);
				if (!sharedEdges.TryGetValue(pair, out List<(NVector2, NVector2)> edges)) {
					edges = new List<(NVector2, NVector2)>();
					sharedEdges[pair] = edges;
				}
				edges.Add((tile.Corners[i], tile.Corners[(i + 1) % n]));
			}
		}

		var portals = new Dictionary<(int, int), NVector2>();
		foreach (KeyValuePair<(int, int), List<(NVector2 A, NVector2 B)>> entry in sharedEdges) {
			BoardTile a = tiles[entry.Key.Item1];
			BoardTile b = tiles[entry.Key.Item2];
			NVector2? best = null;
			float bestLength = float.PositiveInfinity;
			foreach ((NVector2 p, NVector2 q) in entry.Value) {
				foreach (float t in new[] { 0.5f, 0.25f, 0.75f }) {
					NVector2 candidate = p.Lerp(q, t);
					float length = a.Center.DistanceTo(candidate) + candidate.DistanceTo(b.Center);
					if (length >= bestLength)
						continue;
					if (PolygonMath.SegmentStaysInside(a.Corners, a.Center, candidate) && PolygonMath.SegmentStaysInside(b.Corners, b.Center, candidate)) {
						best = candidate;
						bestLength = length;
					}
				}
			}
			if (best == null) {
				(NVector2 p, NVector2 q) = entry.Value.OrderByDescending(e => e.A.DistanceSquaredTo(e.B)).First();
				best = p.Lerp(q, 0.5f);
			}
			portals[entry.Key] = best.Value;
		}
		return portals;
	}

	// A uniform bucket grid over the board, so a point-in-tile lookup only tests
	// the handful of tiles whose bounding box covers the point's bucket.
	private sealed class TileLookup {
		private readonly List<BoardTile> _tiles;
		private readonly Vector2 _origin;
		private readonly float _bucketSize;
		private readonly int _columns;
		private readonly int _rows;
		private readonly List<int>[] _buckets;

		public TileLookup(List<BoardTile> tiles) {
			_tiles = tiles;
			Rect2 board = BoundsOf(tiles[0].Corners);
			float largest = 0.0f;
			foreach (BoardTile tile in tiles) {
				Rect2 bounds = BoundsOf(tile.Corners);
				board = board.Merge(bounds);
				largest = Mathf.Max(largest, Mathf.Max(bounds.Size.X, bounds.Size.Y));
			}
			_origin = board.Position;
			_bucketSize = Mathf.Max(largest, 1.0f);
			_columns = Mathf.Max(1, Mathf.CeilToInt(board.Size.X / _bucketSize));
			_rows = Mathf.Max(1, Mathf.CeilToInt(board.Size.Y / _bucketSize));
			_buckets = new List<int>[_columns * _rows];
			foreach (BoardTile tile in tiles) {
				Rect2 bounds = BoundsOf(tile.Corners);
				(int x0, int y0) = BucketOf(bounds.Position);
				(int x1, int y1) = BucketOf(bounds.End);
				for (int y = y0; y <= y1; y++) {
					for (int x = x0; x <= x1; x++)
						(_buckets[y * _columns + x] ??= new List<int>()).Add(tile.Id);
				}
			}
		}

		public int TileContaining(Vector2 pos) {
			Vector2 local = (pos - _origin) / _bucketSize;
			if (local.X < 0.0f || local.Y < 0.0f || local.X >= _columns || local.Y >= _rows)
				return -1;
			List<int> bucket = _buckets[(int)local.Y * _columns + (int)local.X];
			if (bucket == null)
				return -1;
			foreach (int id in bucket) {
				if (PolygonMath.Contains(_tiles[id].Corners, pos.ToNumerics()))
					return id;
			}
			return -1;
		}

		private (int X, int Y) BucketOf(Vector2 pos) {
			Vector2 local = (pos - _origin) / _bucketSize;
			return (Mathf.Clamp((int)local.X, 0, _columns - 1), Mathf.Clamp((int)local.Y, 0, _rows - 1));
		}

		private static Rect2 BoundsOf(NVector2[] corners) {
			var bounds = new Rect2(corners[0].ToGodot(), Vector2.Zero);
			foreach (NVector2 corner in corners)
				bounds = bounds.Expand(corner.ToGodot());
			return bounds;
		}
	}
}
