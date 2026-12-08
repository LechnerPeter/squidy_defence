using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// The Room Planner's floor patterns besides the Penrose rhombi (PenroseGenerator):
// Penrose's kites and darts, Ammann-Beenker's squares and rhombi, the "hat"
// einstein, and parquet's classic lays - herringbone, chevron, straight, basket
// weave, ladder and windmill. Each is endless, with one or two tile types (0 and
// 1), and each method returns the tiles whose middles lie within `radius` of the
// point `center` of the pattern - in cm, relative to that point, as
// PenroseGenerator returns its tiles - every tile's corners wound the same way
// (positive PolygonMath.SignedArea).
public static class FloorPatterns {
	public readonly struct Tile {
		public readonly int Type;
		public readonly Vector2[] Corners;

		public Tile(int type, Vector2[] corners) {
			Type = type;
			Corners = corners;
		}
	}

	// How far from its own middle a pattern is ever looked at - the planner's furthest
	// slide plus the biggest room's reach. The patterns built by substitution (kites
	// and darts, hats) are always built at least this big, the same way whatever the
	// slide, so sliding never changes them.
	public const float MaxReach = 8000.0f;

	private static readonly double Phi = (1.0 + Math.Sqrt(5.0)) / 2.0;

	// --- Kites and darts ------------------------------------------------------------

	// Half a kite or a dart - a Robinson triangle - its corners named for the whole
	// tile: Apex is a kite's sharp tip or a dart's inner corner, AxisEnd the other end
	// of the tile's line of symmetry, which it shares with its other half, and Other
	// its own side corner.
	private struct Half {
		public bool IsDart;
		public D2 Apex, AxisEnd, Other;
	}

	// Penrose's kites (type 0) and darts (type 1), his P2 tiling. Starts from a "sun"
	// of five kites around the pattern's middle, far bigger than needed, and cuts it
	// up again and again - each kite into two kites and half a dart's worth, each
	// half dart into a kite's half and a smaller half dart - keeping every tile as
	// two mirror-image halves until the end, and only ever cutting up what reaches
	// near `center`. Every two cuttings end on a sun in the middle again, turned 36
	// degrees; every four, on the same sun - so the pattern doesn't change, whatever
	// the tile size and however big it's built. `longSide`: the long side of both
	// tiles; their short sides are that over the golden ratio.
	public static List<Tile> KitesAndDarts(float longSide, Vector2 center, float radius) {
		var middle = new D2(center.X, center.Y);
		double reach = Math.Max(MaxReach, middle.Length + radius) + 2.0 * longSide;
		int cuttings = 0;
		// A sun's narrowest is cos 18 degrees of its reach.
		while (0.95 * longSide * Math.Pow(Phi, cuttings) < reach)
			cuttings += 4;
		double size = longSide * Math.Pow(Phi, cuttings);

		var halves = new List<Half>();
		for (int k = 0; k < 5; k++) {
			double axis = 2.0 * Math.PI * k / 5.0;
			foreach (int side in new[] { -1, 1 })
				halves.Add(new Half { Apex = new D2(0.0, 0.0), AxisEnd = D2.FromAngle(axis) * size, Other = D2.FromAngle(axis + side * Math.PI / 5.0) * size });
		}
		double keep = radius + 2.0 * longSide;
		for (int cutting = 0; cutting < cuttings; cutting++) {
			var next = new List<Half>(halves.Count * 3);
			foreach (Half h in halves) {
				if (!Reaches(h, middle, keep))
					continue;
				if (!h.IsDart) {
					// A whole small kite with its tip at the side corner, and half a dart
					// with its tip at the kite's.
					D2 t = h.Apex + (h.AxisEnd - h.Apex) / Phi;
					D2 s = h.Apex + (h.Other - h.Apex) / (Phi * Phi);
					next.Add(new Half { Apex = h.Other, AxisEnd = t, Other = h.AxisEnd });
					next.Add(new Half { Apex = h.Other, AxisEnd = t, Other = s });
					next.Add(new Half { IsDart = true, Apex = s, AxisEnd = h.Apex, Other = t });
				}
				else {
					// Half a small kite with its tip at the dart's, and a smaller half dart.
					D2 u = h.AxisEnd + (h.Other - h.AxisEnd) / Phi;
					next.Add(new Half { Apex = h.AxisEnd, AxisEnd = h.Apex, Other = u });
					next.Add(new Half { IsDart = true, Apex = u, AxisEnd = h.Other, Other = h.Apex });
				}
			}
			halves = next;
		}

		// Each tile's two halves share its Apex and AxisEnd.
		var unmatched = new Dictionary<(long, long, long, long, bool), Half>();
		var tiles = new List<Tile>();
		double grid = 1e5 / longSide;
		foreach (Half h in halves) {
			var key = (Key(h.Apex.X), Key(h.Apex.Y), Key(h.AxisEnd.X), Key(h.AxisEnd.Y), h.IsDart);
			if (!unmatched.Remove(key, out Half other)) {
				unmatched[key] = h;
				continue;
			}
			D2[] corners = h.IsDart
				? new[] { h.AxisEnd, h.Other, h.Apex, other.Other }   // tip, side, inner corner, side
				: new[] { h.Apex, h.Other, h.AxisEnd, other.Other };  // tip, side, tail, side
			AddTile(tiles, h.IsDart ? 1 : 0, corners, middle, radius);
		}
		return tiles;

		long Key(double coordinate) => (long)Math.Round(coordinate * grid);
	}

	// Whether any of the triangle can be within `distance` of `point`.
	private static bool Reaches(Half h, D2 point, double distance) {
		D2 middle = (h.Apex + h.AxisEnd + h.Other) / 3.0;
		double size = Math.Max((h.Apex - middle).Length, Math.Max((h.AxisEnd - middle).Length, (h.Other - middle).Length));
		return (middle - point).Length <= distance + size;
	}

	// --- Ammann-Beenker -------------------------------------------------------------

	// The grid's offsets: any will do that keep it "regular" (no three lines through
	// one point), which arbitrary values like these do.
	private static readonly double[] OctagonalGamma = { 0.1907, 0.6513, 0.3462, 0.8079 };

	// Ammann-Beenker's squares (type 0) and 45-degree rhombi (type 1), all with sides
	// `edge` long: the eightfold cousin of the Penrose rhombi, made the same way (see
	// PenroseGenerator) from four families of parallel lines 45 degrees apart instead
	// of five 72 degrees apart - every crossing of two lines is one tile, a square
	// where they cross square on. Only lines that pass near `center` are looked at.
	public static List<Tile> AmmannBeenker(float edge, Vector2 center, float radius) {
		const int families = 4;
		var directions = new D2[families];
		for (int m = 0; m < families; m++)
			directions[m] = D2.FromAngle(Math.PI * m / families);
		var middle = new D2(center.X, center.Y);
		// A tile sits at about twice its crossing's place in the grid, in edges.
		D2 gridMiddle = middle / (2.0 * edge);
		double gridReach = radius / (2.0 * edge) + 3.0;
		var tiles = new List<Tile>();
		var strip = new int[families];
		for (int j = 0; j < families; j++) {
			for (int k = j + 1; k < families; k++) {
				D2 dj = directions[j], dk = directions[k];
				double det = dj.X * dk.Y - dj.Y * dk.X;
				(int fromJ, int toJ) = LinesNear(gridMiddle, gridReach, dj, OctagonalGamma[j]);
				(int fromK, int toK) = LinesNear(gridMiddle, gridReach, dk, OctagonalGamma[k]);
				for (int lineJ = fromJ; lineJ <= toJ; lineJ++) {
					for (int lineK = fromK; lineK <= toK; lineK++) {
						double bj = lineJ + OctagonalGamma[j], bk = lineK + OctagonalGamma[k];
						var crossing = new D2((bj * dk.Y - bk * dj.Y) / det, (dj.X * bk - dk.X * bj) / det);
						D2 corner = new D2(0.0, 0.0);
						for (int m = 0; m < families; m++) {
							strip[m] = m == j ? lineJ : m == k ? lineK : (int)Math.Ceiling(crossing.X * directions[m].X + crossing.Y * directions[m].Y - OctagonalGamma[m]);
							corner += directions[m] * strip[m];
						}
						corner *= edge;
						D2[] corners = { corner, corner + dj * edge, corner + (dj + dk) * edge, corner + dk * edge };
						AddTile(tiles, k - j == 2 ? 0 : 1, corners, middle, radius);
					}
				}
			}
		}
		return tiles;
	}

	// The lines of one family that pass within `reach` of `point` (grid space).
	private static (int From, int To) LinesNear(D2 point, double reach, D2 direction, double gamma) {
		double along = point.X * direction.X + point.Y * direction.Y - gamma;
		return ((int)Math.Floor(along - reach), (int)Math.Ceiling(along + reach));
	}

	// --- Hats -----------------------------------------------------------------------

	// How many times HatGenerator's supertiles are built up for the floor: its H
	// supertile is then far bigger than MaxReach even at the smallest hats the
	// planner allows - and always the same one, so the pattern never changes.
	private const int HatSubstitutions = 8;
	private static HatMetaTile _hatSupertile;

	// The hat - the "einstein" monotile, as in the game's Einstein mode (see
	// HatGenerator) - with its mirror images as the second type: about one hat in
	// seven is one. `shortSide`: the hat's short sides; the others are sqrt(3) times
	// that, bar one twice it.
	public static List<Tile> Hats(float shortSide, Vector2 center, float radius) {
		_hatSupertile ??= HatGenerator.BuildSupertile(HatSubstitutions);
		// HatGenerator's metatiles place hats at half HatOutline's scale, and Godot's
		// y axis points down - so y is turned over, as in HatTiling, to keep the
		// mirrored hats the rare ones.
		double unit = 2.0 * shortSide;
		var cut = new HatPoint(center.X / unit, -center.Y / unit);
		var tiles = new List<Tile>();
		foreach (PlacedHat hat in HatGenerator.Flatten(_hatSupertile, HatTransform.Identity, cut, radius / unit + 4.0)) {
			var corners = new D2[HatGenerator.HatOutline.Length];
			for (int i = 0; i < corners.Length; i++) {
				HatPoint p = hat.Transform.Apply(HatGenerator.HatOutline[i]);
				corners[i] = new D2(p.X * unit, -p.Y * unit);
			}
			AddTile(tiles, hat.IsReflected ? 1 : 0, corners, new D2(center.X, center.Y), radius);
		}
		return tiles;
	}

	// --- Herringbone ----------------------------------------------------------------

	// Classic herringbone: planks `width` by `length`, every one at right angles to
	// the ones it meets end on, zig-zagging along x - so each plank lies at 45 degrees
	// to it - laid singly, or in twos or threes side by side (`courses`: double and
	// triple herringbone). Planks one way are type 0, the other way type 1 (the A and
	// B planks herringbone flooring comes as). Made in "plank space", where the planks
	// lie along x and y: a staircase of courses along (1, 1), repeated every (-length,
	// length), then turned 45 degrees.
	public static List<Tile> Herringbone(float width, float length, int courses, Vector2 center, float radius) {
		double w = width, l = length, course = courses * w;
		double half = Math.Sqrt(0.5);
		var middle = new D2(center.X, center.Y);
		// `center` in plank space, and which staircase step (a) and staircase (b) it's in.
		double x = (center.X - center.Y) * half, y = (center.X + center.Y) * half;
		double a = (x + y) / (2.0 * course), b = (y - x) / (2.0 * l);
		double reachA = radius / (Math.Sqrt(2.0) * course) + l / course + 2.0, reachB = radius / (Math.Sqrt(2.0) * l) + 2.0;
		var tiles = new List<Tile>();
		for (int i = (int)Math.Floor(a - reachA); i <= (int)Math.Ceiling(a + reachA); i++) {
			for (int j = (int)Math.Floor(b - reachB); j <= (int)Math.Ceiling(b + reachB); j++) {
				double ox = i * course - j * l, oy = i * course + j * l;
				for (int plank = 0; plank < courses; plank++) {
					AddTile(tiles, 0, Turned(ox, oy + plank * w, l, w), middle, radius);
					AddTile(tiles, 1, Turned(ox + l + plank * w, oy + course - l, w, l), middle, radius);
				}
			}
		}
		return tiles;

		// A plank from plank space into the pattern: turned 45 degrees clockwise.
		D2[] Turned(double left, double top, double sizeX, double sizeY) {
			var corners = new[] { new D2(left, top), new D2(left + sizeX, top), new D2(left + sizeX, top + sizeY), new D2(left, top + sizeY) };
			for (int k = 0; k < 4; k++)
				corners[k] = new D2((corners[k].X + corners[k].Y) * half, (corners[k].Y - corners[k].X) * half);
			return corners;
		}
	}

	// --- Chevron --------------------------------------------------------------------

	// Chevron, or French herringbone: planks cut as parallelograms, their ends at
	// `cutAngle` degrees to their long sides, laid in bands between lines along x that
	// all their ends lie on - leaning one way in one band (type 0) and the other way in
	// the next (type 1: the B planks, A's mirror image), meeting in points along each
	// line. `length`: a plank's long sides; `width`: the distance across them.
	public static List<Tile> Chevron(float width, float length, float cutAngle, Vector2 center, float radius) {
		double angle = cutAngle * Math.PI / 180.0;
		double band = length * Math.Sin(angle);  // between two lines
		double end = width / Math.Sin(angle);    // a plank's end, along a line
		double lean = length * Math.Cos(angle);  // how far a plank's far end is along x from its near end
		var middle = new D2(center.X, center.Y);
		var tiles = new List<Tile>();
		int fromBand = (int)Math.Floor((center.Y - radius) / band) - 1, toBand = (int)Math.Ceiling((center.Y + radius) / band) + 1;
		for (int k = fromBand; k <= toBand; k++) {
			bool a = (k & 1) == 0;
			// Each band's ends start where the band before's finish.
			double top = k * band, start = a ? 0.0 : lean, step = a ? lean : -lean;
			int from = (int)Math.Floor((center.X - radius - lean - end - start) / end) - 1;
			int to = (int)Math.Ceiling((center.X + radius + lean - start) / end) + 1;
			for (int m = from; m <= to; m++) {
				double x0 = start + m * end;
				AddTile(tiles, a ? 0 : 1, new[] { new D2(x0, top), new D2(x0 + end, top), new D2(x0 + end + step, top + band), new D2(x0 + step, top + band) }, middle, radius);
			}
		}
		return tiles;
	}

	// --- Straight lay ---------------------------------------------------------------

	// Planks `width` by `length` laid straight, end to end in rows along x, one tile
	// type. Each row's joints are 1/`stagger` of a plank on from the row before's - 2:
	// half a plank (English bond), 3: a third, 4: a quarter - or, at 0, the lay is
	// "wild", as ship's decks are planked: each row on by anything from a quarter to
	// three quarters of a plank, picked at random but the same every time, and never
	// with its joints right by those two rows before.
	public static List<Tile> Straight(float width, float length, int stagger, Vector2 center, float radius) {
		double w = width, l = length;
		var middle = new D2(center.X, center.Y);
		var tiles = new List<Tile>();
		int fromRow = (int)Math.Floor((center.Y - radius) / w) - 1, toRow = (int)Math.Ceiling((center.Y + radius) / w) + 1;
		double[] shifts = stagger > 0 ? null : WildShifts(fromRow, toRow);
		for (int row = fromRow; row <= toRow; row++) {
			double shift = l * (shifts != null ? shifts[row - fromRow] : Fraction((double)row / stagger));
			int from = (int)Math.Floor((center.X - radius - l - shift) / l) - 1, to = (int)Math.Ceiling((center.X + radius - shift) / l) + 1;
			for (int m = from; m <= to; m++)
				AddTile(tiles, 0, Rectangle(shift + m * l, row * w, l, w), middle, radius);
		}
		return tiles;
	}

	// A wild lay's rows' joints, as shares of a plank, for rows `fromRow` to `toRow` -
	// worked out from row 0 both ways, so each row's are the same whichever rows are
	// asked for.
	private static double[] WildShifts(int fromRow, int toRow) {
		var shifts = new double[toRow - fromRow + 1];
		void Keep(int row, double shift) {
			if (row >= fromRow && row <= toRow)
				shifts[row - fromRow] = shift;
		}
		Keep(0, 0.0);
		// Up from row 0 - to row 1 at least, which row -1 keeps clear of - then down:
		// each row on from its neighbor nearer row 0, and clear of the row past that.
		double rowOne = 0.0;
		foreach (int way in new[] { 1, -1 }) {
			double before = 0.0, twoBefore = way > 0 ? double.NaN : rowOne;
			int last = way > 0 ? Math.Max(toRow, 1) : fromRow;
			for (int row = way; way > 0 ? row <= last : row >= last; row += way) {
				double shift = WildStep(before, twoBefore, way, Random(row));
				Keep(row, shift);
				if (row == 1)
					rowOne = shift;
				twoBefore = before;
				before = shift;
			}
		}
		return shifts;
	}

	// A wild lay's next row's joints: on from `before`, the row before's, by a quarter
	// to three quarters of a plank (forwards or backwards, as `way` says), and at least
	// 0.15 of a plank from `twoBefore`, the row before that's (if any) - `pick`, from 0
	// to 1, saying where in what's left.
	private static double WildStep(double before, double twoBefore, int way, double pick) {
		var spans = new List<(double From, double To)> { (0.25, 0.75) };
		if (!double.IsNaN(twoBefore)) {
			// The step that would line up with twoBefore, and those near it, going round.
			double clash = Fraction(way * (twoBefore - before));
			foreach (double near in new[] { clash - 1.0, clash, clash + 1.0 }) {
				var left = new List<(double From, double To)>();
				foreach ((double from, double to) in spans) {
					if (near + 0.15 <= from || near - 0.15 >= to) {
						left.Add((from, to));
						continue;
					}
					if (near - 0.15 > from)
						left.Add((from, near - 0.15));
					if (near + 0.15 < to)
						left.Add((near + 0.15, to));
				}
				spans = left;
			}
		}
		double along = pick * spans.Sum(span => span.To - span.From);
		foreach ((double from, double to) in spans) {
			if (along < to - from)
				return Fraction(before + way * (from + along));
			along -= to - from;
		}
		return Fraction(before + way * spans[^1].To);
	}

	private static double Fraction(double value) => value - Math.Floor(value);

	// A number in [0, 1), the same every time for the same row.
	private static double Random(int row) {
		ulong v = (ulong)(uint)row * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL;
		v ^= v >> 30;
		v *= 0xBF58476D1CE4E5B9UL;
		v ^= v >> 27;
		v *= 0x94D049BB133111EBUL;
		v ^= v >> 31;
		return (v >> 11) * (1.0 / 9007199254740992.0);
	}

	// --- Basket weave, ladder, windmill ----------------------------------------------

	// Basket weave: squares of `planks` planks `width` wide side by side - so the
	// planks are `planks` times as long as wide - running along x in one square (type
	// 0) and along y in the next (type 1), like a chessboard.
	public static List<Tile> BasketWeave(float width, int planks, Vector2 center, float radius) {
		double w = width, side = planks * w;
		var middle = new D2(center.X, center.Y);
		var tiles = new List<Tile>();
		foreach ((int i, int j) in CellsNear(center, radius, side, side)) {
			bool alongX = ((i + j) & 1) == 0;
			for (int plank = 0; plank < planks; plank++) {
				D2[] corners = alongX
					? Rectangle(i * side, j * side + plank * w, side, w)
					: Rectangle(i * side + plank * w, j * side, w, side);
				AddTile(tiles, alongX ? 0 : 1, corners, middle, radius);
			}
		}
		return tiles;
	}

	// Ladder: rows of planks `width` by `length` end to end along x (the rails, type
	// 0), each row's joints half a plank on from the last's, between rows of planks
	// side by side across them (the rungs, type 1).
	public static List<Tile> Ladder(float width, float length, Vector2 center, float radius) {
		double w = width, l = length, step = w + l; // a rail and its rungs
		var middle = new D2(center.X, center.Y);
		var tiles = new List<Tile>();
		int fromRow = (int)Math.Floor((center.Y - radius) / step) - 1, toRow = (int)Math.Ceiling((center.Y + radius) / step) + 1;
		for (int row = fromRow; row <= toRow; row++) {
			double top = row * step, shift = (row & 1) == 0 ? 0.0 : l / 2.0;
			int from = (int)Math.Floor((center.X - radius - l - shift) / l) - 1, to = (int)Math.Ceiling((center.X + radius - shift) / l) + 1;
			for (int m = from; m <= to; m++)
				AddTile(tiles, 0, Rectangle(shift + m * l, top, l, w), middle, radius);
			from = (int)Math.Floor((center.X - radius) / w) - 2;
			to = (int)Math.Ceiling((center.X + radius) / w) + 1;
			for (int m = from; m <= to; m++)
				AddTile(tiles, 1, Rectangle(m * w, top + w, w, l), middle, radius);
		}
		return tiles;
	}

	// Windmill: four planks `width` by `length` round a square insert (type 1) as long
	// as their length less their width, turning like a windmill's sails (type 0) - a
	// square of their length and width together, laid in a grid.
	public static List<Tile> Windmill(float width, float length, Vector2 center, float radius) {
		double a = Math.Max(width, length), b = Math.Min(width, length), cell = a + b;
		var middle = new D2(center.X, center.Y);
		var tiles = new List<Tile>();
		foreach ((int i, int j) in CellsNear(center, radius, cell, cell)) {
			double x = i * cell, y = j * cell;
			AddTile(tiles, 0, Rectangle(x, y, a, b), middle, radius);
			AddTile(tiles, 0, Rectangle(x + a, y, b, a), middle, radius);
			AddTile(tiles, 0, Rectangle(x + b, y + a, a, b), middle, radius);
			AddTile(tiles, 0, Rectangle(x, y + b, b, a), middle, radius);
			if (a - b > 1e-6)
				AddTile(tiles, 1, Rectangle(x + b, y + b, a - b, a - b), middle, radius);
		}
		return tiles;
	}

	// --- Shared ---------------------------------------------------------------------

	private static D2[] Rectangle(double left, double top, double sizeX, double sizeY) =>
		new[] { new D2(left, top), new D2(left + sizeX, top), new D2(left + sizeX, top + sizeY), new D2(left, top + sizeY) };

	// The cells of a grid of `cellX` by `cellY` cells, from 0, 0, that tiles within
	// `radius` of `center` can lie in.
	private static IEnumerable<(int I, int J)> CellsNear(Vector2 center, double radius, double cellX, double cellY) {
		int fromJ = (int)Math.Floor((center.Y - radius) / cellY) - 1, toJ = (int)Math.Ceiling((center.Y + radius) / cellY) + 1;
		int fromI = (int)Math.Floor((center.X - radius) / cellX) - 1, toI = (int)Math.Ceiling((center.X + radius) / cellX) + 1;
		for (int j = fromJ; j <= toJ; j++) {
			for (int i = fromI; i <= toI; i++)
				yield return (i, j);
		}
	}

	// Adds the tile if its middle is within `radius` of `middle`, relative to it and
	// wound the usual way.
	private static void AddTile(List<Tile> tiles, int type, D2[] corners, D2 middle, double radius) {
		D2 sum = new D2(0.0, 0.0);
		foreach (D2 corner in corners)
			sum += corner;
		if ((sum / corners.Length - middle).Length > radius)
			return;
		var points = new Vector2[corners.Length];
		for (int i = 0; i < corners.Length; i++)
			points[i] = new Vector2((float)(corners[i].X - middle.X), (float)(corners[i].Y - middle.Y));
		if (PolygonMath.SignedArea(points) < 0.0f)
			Array.Reverse(points);
		tiles.Add(new Tile(type, points));
	}

	// A point in double precision - the substitution patterns are built from far
	// bigger tiles down, which float can't follow to a fraction of a millimetre.
	private readonly struct D2 {
		public readonly double X, Y;

		public D2(double x, double y) {
			X = x;
			Y = y;
		}

		public static D2 operator +(D2 a, D2 b) => new D2(a.X + b.X, a.Y + b.Y);
		public static D2 operator -(D2 a, D2 b) => new D2(a.X - b.X, a.Y - b.Y);
		public static D2 operator *(D2 a, double s) => new D2(a.X * s, a.Y * s);
		public static D2 operator /(D2 a, double s) => new D2(a.X / s, a.Y / s);
		public double Length => Math.Sqrt(X * X + Y * Y);
		public static D2 FromAngle(double angle) => new D2(Math.Cos(angle), Math.Sin(angle));
	}
}
