using Godot;
using System;
using System.Collections.Generic;

// Einstein mode's shape slider. The hat is one member of a continuous family of
// tiles from the same paper, Tile(a, b): the same 14 corners, with every side
// pointing the same way, but the hat's short sides (length 1) stretched to a and
// its long ones (sqrt 3) to b. The hat is Tile(1, sqrt 3) and its sibling the
// turtle Tile(sqrt 3, 1), with the equilateral Tile(1, 1) halfway between - and
// every tiling by hats turns into a tiling by any Tile(a, b) just by stretching its
// sides the same way, tile for tile, neighbor for neighbor. So the board's whole
// layout carries over unchanged as it morphs: only where its corners sit moves.
//
// That works because each hat's short sides add up to nothing around its outline,
// and so do its long ones, separately. Walking the board's edges from one fixed
// corner, every other corner is reached by some number of short-side steps plus
// some number of long-side steps - the same sums whichever way round it's reached -
// and Tile(a, b) only rescales those two sums.
public sealed class HatMorph {
	// The paper's parameterization: Tile(a, b) with (a, b) = (sin angle, cos angle),
	// from the hat at 30 degrees to the turtle at 60.
	private const float HatAngle = Mathf.Pi / 6.0f;
	private const float TurtleAngle = Mathf.Pi / 3.0f;

	private readonly Vector2 _origin;     // the fixed corner everything is measured from
	private readonly Vector2[] _shortSum; // per vertex: its short-side steps from _origin, at hat size
	private readonly Vector2[] _longSum;  // per vertex: its long-side steps from _origin, at hat size
	private readonly Vector2[][] _hatCorners;
	private readonly Vector2[] _hatCenters;
	private readonly Vector2[] _hatVertices;

	// The hat, unrotated and at board scale, wound like every tile, with each side's
	// kind - what each tile is a rotated or mirrored copy of (see _copyOf).
	private readonly Vector2[] _canonicalSides;
	private readonly bool[] _canonicalSideIsShort;

	// Per tile, how it's placed as a copy of the canonical hat: its corner `Start` is
	// the canonical corner 0, the rest following in `Step` (+1, or -1 for a mirrored
	// copy), and `Basis` turns (and maybe mirrors) the canonical hat to match. None of
	// that changes as the tiles morph, which is how every tile's Center - the roomiest
	// point inside it - can follow from the canonical tile's alone.
	private readonly (int Start, int Step, Transform2D Basis)?[] _copyOf;

	public HatMorph(List<BoardTile> tiles, List<BoardVertex> vertices) {
		_hatCorners = new Vector2[tiles.Count][];
		_hatCenters = new Vector2[tiles.Count];
		foreach (BoardTile tile in tiles) {
			_hatCorners[tile.Id] = (Vector2[])tile.Corners.Clone();
			_hatCenters[tile.Id] = tile.Center;
		}
		_hatVertices = new Vector2[vertices.Count];
		foreach (BoardVertex vertex in vertices)
			_hatVertices[vertex.Id] = vertex.Position;

		// A short side is the board's shortest edge; a long one is sqrt(3) times it.
		float shortest = float.PositiveInfinity;
		foreach (BoardTile tile in tiles) {
			for (int i = 0; i < tile.Corners.Length; i++)
				shortest = Mathf.Min(shortest, tile.Corners[i].DistanceTo(tile.Corners[(i + 1) % tile.Corners.Length]));
		}
		float splitLength = shortest * 1.37f; // between 1 and sqrt(3)

		(_origin, _shortSum, _longSum) = DecomposeVertices(tiles, vertices, splitLength);

		Vector2[] canonical = CanonicalHat(shortest);
		_canonicalSides = new Vector2[canonical.Length];
		_canonicalSideIsShort = new bool[canonical.Length];
		for (int i = 0; i < canonical.Length; i++) {
			_canonicalSides[i] = canonical[(i + 1) % canonical.Length] - canonical[i];
			_canonicalSideIsShort[i] = _canonicalSides[i].Length() < splitLength;
		}

		_copyOf = new (int, int, Transform2D)?[tiles.Count];
		int unmatched = 0;
		foreach (BoardTile tile in tiles) {
			_copyOf[tile.Id] = MatchCopy(tile.Corners, canonical);
			if (_copyOf[tile.Id] == null)
				unmatched++;
		}
		if (unmatched > 0)
			GD.PushWarning($"HatMorph: {unmatched} tile(s) aren't a copy of the hat - their centers won't follow the morph exactly.");
	}

	// The hat itself, in HatGenerator.HatOutline's shape at board scale.
	private static Vector2[] CanonicalHat(float shortSide) {
		HatPoint[] outline = HatGenerator.OutlineWithStraightCorner();
		var corners = new Vector2[outline.Length];
		for (int i = 0; i < outline.Length; i++)
			corners[i] = new Vector2((float)outline[i].X, (float)-outline[i].Y) * shortSide; // y flipped, as on the board (see HatTiling.Generate)
		if (PolygonMath.SignedArea(corners) < 0.0f)
			Array.Reverse(corners);
		Vector2 first = corners[0];
		for (int i = 0; i < corners.Length; i++)
			corners[i] -= first;
		return corners;
	}

	// Walks every edge out from the corner nearest the board's middle (so the board
	// grows and shrinks around its middle as it morphs), adding each edge to its
	// end's short or long sum. Reaching a corner a second way must give the same sums -
	// checked, since a board with a hole in it wouldn't.
	private static (Vector2 Origin, Vector2[] Short, Vector2[] Long) DecomposeVertices(List<BoardTile> tiles, List<BoardVertex> vertices, float splitLength) {
		var edges = new List<(int To, Vector2 Step)>[vertices.Count];
		foreach (BoardTile tile in tiles) {
			int n = tile.Corners.Length;
			for (int i = 0; i < n; i++) {
				int a = tile.CornerVertexIds[i];
				int b = tile.CornerVertexIds[(i + 1) % n];
				Vector2 step = tile.Corners[(i + 1) % n] - tile.Corners[i];
				(edges[a] ??= new List<(int, Vector2)>()).Add((b, step));
				(edges[b] ??= new List<(int, Vector2)>()).Add((a, -step));
			}
		}

		var shortSum = new Vector2[vertices.Count];
		var longSum = new Vector2[vertices.Count];
		var reached = new bool[vertices.Count];
		int root = 0;
		for (int v = 1; v < vertices.Count; v++) {
			if (vertices[v].Position.LengthSquared() < vertices[root].Position.LengthSquared())
				root = v;
		}
		int mismatches = 0;
		var queue = new Queue<int>();
		reached[root] = true;
		queue.Enqueue(root);
		while (queue.Count > 0) {
			int v = queue.Dequeue();
			if (edges[v] == null)
				continue;
			foreach ((int to, Vector2 step) in edges[v]) {
				bool isShort = step.Length() < splitLength;
				Vector2 s = shortSum[v] + (isShort ? step : Vector2.Zero);
				Vector2 l = longSum[v] + (isShort ? Vector2.Zero : step);
				if (reached[to]) {
					if (s.DistanceTo(shortSum[to]) + l.DistanceTo(longSum[to]) > 0.05f)
						mismatches++;
					continue;
				}
				shortSum[to] = s;
				longSum[to] = l;
				reached[to] = true;
				queue.Enqueue(to);
			}
		}
		if (mismatches > 0 && OS.IsDebugBuild())
			GD.PushWarning($"HatMorph: {mismatches} edge(s) disagree on how far their corners are - the board can't morph cleanly.");
		return (vertices[root].Position, shortSum, longSum);
	}

	// Which corner of `corners` is the canonical hat's corner 0, which way round the
	// rest follow, and the turn (or mirroring) between them - or null if `corners`
	// isn't a copy of the hat at all.
	private static (int, int, Transform2D)? MatchCopy(Vector2[] corners, Vector2[] canonical) {
		int n = canonical.Length;
		if (corners.Length != n)
			return null;
		Vector2 firstSide = canonical[1] - canonical[0];
		foreach (int step in new[] { 1, -1 }) {
			for (int start = 0; start < n; start++) {
				Vector2 side = corners[Wrap(start + step, n)] - corners[start];
				if (Mathf.Abs(side.Length() - firstSide.Length()) > 0.05f)
					continue;
				Transform2D basis;
				if (step == 1) {
					float turn = side.Angle() - firstSide.Angle();
					basis = new Transform2D(new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)), new Vector2(-Mathf.Sin(turn), Mathf.Cos(turn)), Vector2.Zero);
				}
				else {
					float mirrorAxis = side.Angle() + firstSide.Angle(); // twice the mirror line's angle
					basis = new Transform2D(new Vector2(Mathf.Cos(mirrorAxis), Mathf.Sin(mirrorAxis)), new Vector2(Mathf.Sin(mirrorAxis), -Mathf.Cos(mirrorAxis)), Vector2.Zero);
				}
				bool matches = true;
				for (int j = 0; j < n && matches; j++)
					matches = (corners[Wrap(start + step * j, n)] - corners[start]).DistanceTo(basis.BasisXform(canonical[j] - canonical[0])) < 0.05f;
				if (matches)
					return (start, step, basis);
			}
		}
		return null;
	}

	private static int Wrap(int i, int n) => ((i % n) + n) % n;

	// How much the hat's short and long sides are each stretched at `amount` (0 = hat,
	// 1 = turtle), with the tile's area kept at the hat's so the board keeps its size.
	private (float Short, float Long) Stretch(float amount) {
		float angle = Mathf.Lerp(HatAngle, TurtleAngle, Mathf.Clamp(amount, 0.0f, 1.0f));
		float shortStretch = Mathf.Sin(angle) / Mathf.Sin(HatAngle);
		float longStretch = Mathf.Cos(angle) / Mathf.Cos(HatAngle);
		float keepArea = Mathf.Sqrt(Mathf.Abs(PolygonMath.SignedArea(CanonicalAt(1.0f, 1.0f)) / PolygonMath.SignedArea(CanonicalAt(shortStretch, longStretch))));
		return (shortStretch * keepArea, longStretch * keepArea);
	}

	private Vector2[] CanonicalAt(float shortStretch, float longStretch) {
		var corners = new Vector2[_canonicalSides.Length];
		for (int i = 1; i < corners.Length; i++)
			corners[i] = corners[i - 1] + _canonicalSides[i - 1] * (_canonicalSideIsShort[i - 1] ? shortStretch : longStretch);
		return corners;
	}

	// Moves every corner and center of the board to Tile(a, b) at `amount` - see the
	// class comment. 0 puts the generated hats back exactly as they were.
	public void Apply(float amount, List<BoardTile> tiles, List<BoardVertex> vertices) {
		if (amount <= 0.0f) {
			foreach (BoardTile tile in tiles) {
				tile.Corners = (Vector2[])_hatCorners[tile.Id].Clone();
				tile.Center = _hatCenters[tile.Id];
			}
			foreach (BoardVertex vertex in vertices)
				vertex.Position = _hatVertices[vertex.Id];
			return;
		}

		(float shortStretch, float longStretch) = Stretch(amount);
		foreach (BoardVertex vertex in vertices)
			vertex.Position = _origin + _shortSum[vertex.Id] * shortStretch + _longSum[vertex.Id] * longStretch;

		Vector2[] canonical = CanonicalAt(shortStretch, longStretch);
		var outline = new HatPoint[canonical.Length];
		for (int i = 0; i < canonical.Length; i++)
			outline[i] = new HatPoint(canonical[i].X, canonical[i].Y);
		HatPoint roomiest = HatGenerator.VisualCenter(outline).Center;
		var canonicalCenter = new Vector2((float)roomiest.X, (float)roomiest.Y);

		foreach (BoardTile tile in tiles) {
			var corners = new Vector2[tile.CornerVertexIds.Length];
			for (int i = 0; i < corners.Length; i++)
				corners[i] = vertices[tile.CornerVertexIds[i]].Position;
			tile.Corners = corners;
			tile.Center = _copyOf[tile.Id] is (int start, _, Transform2D basis)
				? corners[start] + basis.BasisXform(canonicalCenter)
				: PolygonMath.VertexAverage(corners);
		}
	}

	// A tile as it was generated - the hat the board morphs from (see GridFile).
	public (Vector2[] Corners, Vector2 Center) HatShape(int tileId) => (_hatCorners[tileId], _hatCenters[tileId]);

	// What Tile(a, b) a morph amount is, normalized so its short side is 1.
	public static string Describe(float amount) {
		if (amount <= 0.0f)
			return "Hat";
		if (amount >= 1.0f)
			return "Turtle";
		float angle = Mathf.Lerp(HatAngle, TurtleAngle, amount);
		float a = Mathf.Sin(angle), b = Mathf.Cos(angle);
		return $"Tile(1, {b / a:0.00})";
	}
}
