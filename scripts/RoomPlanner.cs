using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

// Room Planner (from the title screen): lays a real Penrose floor - thick and thin
// rhombi, oak and walnut to start with (photos of real wood, in colors of your
// choosing) - into a room of a given size, in centimetres (1 world unit = 1 cm).
// The tiling covers the room plus a margin of padding all round, and can be slid
// and turned under the room's walls to choose where it gets cut; every change
// updates what it takes: whole tiles, tiles that need cutting to fit along a wall,
// and awkwardly small cut pieces.
//
// Unlike the game's boards, the pattern is a true Penrose tiling (see
// PenroseGenerator.GenuineGamma), so every tile can be turned to obey the matching
// rules (see PenroseTileRules). The automatic orientation now and then leaves a few
// that don't; they're outlined, and can be fixed by hand just as in the game's
// Penrose View. Each fix is kept as a change to the endless pattern itself (see
// TileEdit), so it survives the pattern being slid, turned or rebuilt - and the
// planner being closed. A whole plan can be saved under a name, to load back
// exactly as it was (see Saved layouts).
public partial class RoomPlanner : Node2D {
	private const string ConfigPath = "user://room_planner.cfg";
	private const string ExportDir = "user://room_plans";
	private const string LayoutsDir = "user://room_layouts";
	private const string TitleScenePath = "res://scenes/Title.tscn";
	private const float PanelWidth = 340.0f;

	// A cut piece smaller than this share of its tile is flagged - fiddly to cut and
	// easy to break, so worth sliding the pattern to avoid.
	private const float SmallCutShare = 0.2f;

	// Past this many tiles the floor gets too slow to rebuild while dragging.
	private const int MaxTiles = 25000;

	// How far the pattern can be slid from where it starts - the pattern never repeats,
	// so there's always fresh layout further out, but generating it costs more the
	// farther out it is.
	private const float MaxPatternOffset = 2000.0f;

	// A press that moves less than this far on screen before it's released is a click.
	private const float ClickSlop = 5.0f;

	private const float MinZoom = 0.1f;
	private const float MaxZoom = 12.0f;
	private const float ZoomStep = 1.1f;

	private static readonly Color Background = new Color(0.08f, 0.1f, 0.14f);
	private static readonly Color PaddingBackground = new Color(0.12f, 0.14f, 0.19f);
	private static readonly Color Oak = new Color(0.84f, 0.67f, 0.44f);    // the thick tiles' starting color
	private static readonly Color Walnut = new Color(0.38f, 0.25f, 0.17f); // the thin tiles'
	private static readonly Color Joint = new Color(0.1f, 0.07f, 0.05f, 0.9f);
	private static readonly Color Wall = new Color(0.95f, 0.95f, 0.97f);
	private static readonly Color SmallCutTint = new Color(1.0f, 0.25f, 0.2f, 0.55f);
	private static readonly Color HoverOutline = new Color(1.0f, 0.85f, 0.3f);
	private static readonly Color RuleBreakerOutline = new Color(1.0f, 1.0f, 0.0f, 0.95f); // as in the game's Penrose View
	private static readonly Color ArcRed = new Color(1.0f, 0.25f, 0.25f, 0.8f);
	private static readonly Color ArcBlue = new Color(0.35f, 0.5f, 1.0f, 0.8f);

	// How much darker than its wood's color a tile can come out - no two pieces of
	// wood are quite alike.
	private const float WoodShadeSpread = 0.08f;

	// Where a wood photo's colors start easing towards white rather than going on
	// growing (see Shoulder).
	private const float ShoulderStart = 0.8f;

	private enum Placement {
		Whole,   // entirely inside the room
		Cut,     // crosses a wall: needs cutting to fit
		Outside, // only in the padding
	}

	// One tile as laid on the floor, in world space.
	private sealed class FloorTile {
		public int BoardId;                                         // its tile in _board
		public bool IsThin;
		public Vector2[] Corners;
		public Placement Placement;
		public Vector2[][] InsideParts = Array.Empty<Vector2[]>(); // a cut tile's piece(s) inside the room
		public float Area;
		public float InsideArea;
		public bool IsSmallCut => Placement == Placement.Cut && InsideArea < Area * SmallCutShare;
		public Vector2 PatternCenter;    // where it is in the endless pattern (see ToPattern)
		public Transform2D WoodUv;       // takes a world point to its spot on the wood photo (see LayWood)
		public float WoodShade = 1.0f;
	}

	// A photo of real wood veneer for one tile type (see res://textures/wood/CREDITS.txt)
	// and the texture made from it in that type's color.
	private sealed class Wood {
		public string Path;
		public float SizeCm;        // the width of wood the photo shows - they're square
		public bool GrainDown;      // the grain runs down the photo, else across it
		public int Width, Height;   // the photo's, in pixels
		public byte[] Pixels;       // the photo, 3 bytes a pixel (red, green, blue), then its mipmaps; null if it couldn't be loaded
		public long[][] Counts;     // for each channel, how many of the photo's pixels have each value
		public byte[] Shaded;       // Tinted's work space, kept rather than made anew for every color
		public ImageTexture Texture;
		public Color TextureColor;  // the color Texture was made in
	}

	// Which way the grain runs on each tile.
	private enum Grain {
		Sides,        // along a pair of sides - how tiles cut from a plank come out
		LongDiagonal, // from one sharp corner to the other
	}

	// One hand fix: a tile turned round, or tiles that changed shape together (a
	// rotated circle - three tiles re-laid in their hexagon), recorded in pattern
	// coordinates - the endless pattern's own, measured in tile edges - so it finds
	// the same tiles again wherever the pattern is slid, however it's turned, and at
	// any tile size (see ApplyFixes).
	private sealed class TileEdit {
		public Vector2[] OldCenters;
		public bool[] NewThin;
		public Vector2[][] NewCorners;
	}

	// Settings, in cm and degrees - kept between sessions (see LoadSettings).
	private float _edge = 20.0f;
	private float _roomWidth = 555.0f;
	private float _roomDepth = 300.0f;
	private float _padding = 20.0f;
	private float _rotationDegrees;
	// Where in the endless pattern the room's center sits - PenroseGenerator's
	// cutoutCenter. Sliding the pattern moves this.
	private Vector2 _patternOffset;
	private Color _thickColor = Oak;
	private Color _thinColor = Walnut;
	private string _thickMaterial = "Oak";  // what each tile type is made of - for the export's shopping data
	private string _thinMaterial = "Walnut";
	private bool _showRules = true;
	private bool _showWood = true;
	private Grain _grain = Grain.Sides;
	private readonly List<List<TileEdit>> _fixes = new List<List<TileEdit>>(); // oldest first, one list per action (so Undo takes back a whole button press)

	private readonly Wood _thickWood = new Wood { Path = "res://textures/wood/oak.jpg", SizeCm = 183.0f, GrainDown = true };
	private readonly Wood _thinWood = new Wood { Path = "res://textures/wood/walnut.jpg", SizeCm = 100.0f, GrainDown = false };

	// The saved layout last saved or loaded ("" for none) - see Saved layouts.
	private string _layoutName = "";

	// The pattern around the room, as BoardTiles relative to _patternOffset and not yet
	// turned - what the rules, and every fix, work on.
	private List<BoardTile> _board = new List<BoardTile>();
	private List<BoardVertex> _vertices = new List<BoardVertex>();
	private HashSet<int> _ruleBreakers = new HashSet<int>(); // _board ids
	private readonly List<FloorTile> _floor = new List<FloorTile>();
	private bool _dirty = true;
	private bool _tooManyTiles;
	private int _hovered = -1; // _floor index

	private Camera2D _camera;
	private MouseButton _pressedButton = MouseButton.None;
	private Vector2 _pressPosition;
	private bool _pressMoved;

	private CanvasLayer _panelLayer;
	private LineEdit _layoutNameField;
	private OptionButton _layoutList;
	private readonly List<string> _layoutPaths = new List<string>(); // the file behind each of _layoutList's items
	private Button _loadButton;
	private Button _deleteButton;
	private Label _layoutStatus;
	private ConfirmationDialog _confirm;
	private Action _confirmed; // what _confirm's OK does
	private Label _shapeInfo;
	private ColorRect _thickSwatch;
	private ColorRect _thinSwatch;
	private Label _rotationLabel;
	private HSlider _rotationSlider;
	private Label _ruleInfo;
	private Label _status;
	private readonly Dictionary<string, Label> _countLabels = new Dictionary<string, Label>();
	private Label _ratioInfo;
	private Label _summary;
	private Label _exportStatus;
	private Label _hoverInfo;

	public override void _Ready() {
		LoadSettings();
		// The wood photos are drawn mipmapped, so they don't shimmer zoomed out, and
		// repeat past their edges - they tile seamlessly.
		TextureFilter = TextureFilterEnum.LinearWithMipmaps;
		TextureRepeat = TextureRepeatEnum.Enabled;
		LoadPhoto(_thickWood);
		LoadPhoto(_thinWood);
		_camera = new Camera2D();
		AddChild(_camera);
		_camera.MakeCurrent();
		_confirm = new ConfirmationDialog { Title = "Room Planner", DialogAutowrap = true, MinSize = new Vector2I(380, 0) };
		_confirm.Confirmed += () => {
			Action confirmed = _confirmed;
			_confirmed = null;
			confirmed?.Invoke();
		};
		_confirm.Canceled += () => _confirmed = null;
		AddChild(_confirm);
		BuildPanel();
		Regenerate();
		FitView();
	}

	public override void _ExitTree() => SaveSettings();

	public override void _Process(double delta) {
		if (_dirty)
			Regenerate();
		if (_showWood) {
			UpdateWood(_thickWood, _thickColor);
			UpdateWood(_thinWood, _thinColor);
		}
	}

	private Rect2 Room => new Rect2(0.0f, 0.0f, _roomWidth, _roomDepth);
	private Rect2 PaddedRoom => Room.Grow(_padding);

	private Vector2 ToWorld(Vector2 boardPoint) => boardPoint.Rotated(Mathf.DegToRad(_rotationDegrees)) + Room.GetCenter();
	private Vector2 ToPattern(Vector2 boardPoint) => (boardPoint + _patternOffset) / _edge;
	private Vector2 FromPattern(Vector2 patternPoint) => patternPoint * _edge - _patternOffset;

	private static Vector2 Average(Vector2[] points) {
		Vector2 sum = Vector2.Zero;
		foreach (Vector2 p in points)
			sum += p;
		return sum / points.Length;
	}

	// --- The pattern ----------------------------------------------------------------

	// Rebuilds everything from the settings: the stretch of pattern under the padded
	// room (and a few tiles round it, so circles at the edge stay whole), oriented to
	// the matching rules, with the hand fixes applied again on top.
	private void Regenerate() {
		_dirty = false;
		_board = new List<BoardTile>();
		_vertices = new List<BoardVertex>();
		Rect2 padded = PaddedRoom;
		float thickArea = _edge * _edge * Mathf.Sin(Mathf.DegToRad(72.0f));
		float thinArea = _edge * _edge * Mathf.Sin(Mathf.DegToRad(36.0f));
		float phi = (1.0f + Mathf.Sqrt(5.0f)) / 2.0f;
		float meanArea = (phi * thickArea + thinArea) / (phi + 1.0f); // thick tiles outnumber thin ones by the golden ratio
		_tooManyTiles = padded.Area / meanArea > MaxTiles;
		if (!_tooManyTiles) {
			Rect2 keep = padded.Grow(3.0f * _edge);
			var near = new List<PenroseTileInstance>();
			// The generator keeps tiles whose centers are within `radius` of the room's
			// center, so reach the corners of `keep`; only those inside it are kept.
			foreach (PenroseTileInstance raw in PenroseGenerator.Generate(_edge, keep.Size.Length() / 2.0f, _patternOffset, PenroseGenerator.GenuineGamma)) {
				if (keep.HasPoint(ToWorld(Average(raw.Corners))))
					near.Add(raw);
			}
			(_board, _vertices) = PenroseTiling.Orient(near, _edge, repair: false);
			if (ApplyFixes())
				_vertices = PenroseTiling.BuildAdjacency(_board);
		}
		Refresh();
	}

	// After anything changes the pattern or how it lies: which tiles break the rules,
	// and the floor laid from it.
	private void Refresh() {
		var instances = new List<PenroseTileInstance>(_board.Count);
		foreach (BoardTile tile in _board)
			instances.Add(new PenroseTileInstance { Kind = tile.IsThin ? TileKind.Thin : TileKind.Thick, Corners = tile.Corners });
		_ruleBreakers = PenroseTileRules.FindProblemTiles(instances, _edge);
		BuildFloor();
		UpdateCounts();
		UpdateRuleInfo();
		UpdateHover();
		QueueRedraw();
	}

	// Lays the pattern into the room, sorting each tile by where it lands.
	private void BuildFloor() {
		_floor.Clear();
		_hovered = -1;
		Rect2 room = Room;
		Rect2 padded = PaddedRoom;
		Vector2[] roomOutline = Outline(room);
		Vector2[] paddedOutline = Outline(padded);
		foreach (BoardTile boardTile in _board) {
			var corners = new Vector2[boardTile.Corners.Length];
			for (int i = 0; i < corners.Length; i++)
				corners[i] = ToWorld(boardTile.Corners[i]);
			Rect2 bounds = BoundsOf(corners);
			if (!bounds.Intersects(padded) || (!padded.Encloses(bounds) && Geometry2D.IntersectPolygons(corners, paddedOutline).Count == 0))
				continue;
			var tile = new FloorTile {
				BoardId = boardTile.Id,
				IsThin = boardTile.IsThin,
				Corners = corners,
				Area = Mathf.Abs(PolygonMath.SignedArea(corners)),
				PatternCenter = ToPattern(Average(boardTile.Corners)),
			};
			if (room.Grow(0.01f).Encloses(bounds)) {
				tile.Placement = Placement.Whole;
				tile.InsideArea = tile.Area;
			}
			else {
				Godot.Collections.Array<Vector2[]> parts = bounds.Intersects(room) ? Geometry2D.IntersectPolygons(corners, roomOutline) : new Godot.Collections.Array<Vector2[]>();
				float inside = 0.0f;
				foreach (Vector2[] part in parts)
					inside += Mathf.Abs(PolygonMath.SignedArea(part));
				// A sliver this thin is a rounding artifact of a corner touching the
				// wall, not a piece anyone would cut.
				if (inside < 0.01f) {
					tile.Placement = Placement.Outside;
				}
				else {
					tile.Placement = Placement.Cut;
					tile.InsideParts = new Vector2[parts.Count][];
					for (int i = 0; i < parts.Count; i++)
						tile.InsideParts[i] = parts[i];
					tile.InsideArea = inside;
				}
			}
			_floor.Add(tile);
		}
		LayWood();
	}

	private static Vector2[] Outline(Rect2 rect) => new[] {
		rect.Position, new Vector2(rect.End.X, rect.Position.Y), rect.End, new Vector2(rect.Position.X, rect.End.Y),
	};

	private static Rect2 BoundsOf(Vector2[] corners) {
		var bounds = new Rect2(corners[0], Vector2.Zero);
		foreach (Vector2 corner in corners)
			bounds = bounds.Expand(corner);
		return bounds;
	}

	// --- Wood -----------------------------------------------------------------------

	// Cuts each tile's piece of wood: from a random spot on its type's photo, with the
	// grain running the chosen way - either way round - and a slightly random shade.
	// The randomness comes from where the tile is in the pattern, so a tile keeps its
	// piece of wood as the pattern is slid or turned.
	private void LayWood() {
		foreach (FloorTile tile in _floor) {
			Wood wood = tile.IsThin ? _thinWood : _thickWood;
			uint random = Seed(tile.PatternCenter);
			Vector2 grain = GrainDirection(tile.Corners);
			if (NextRandom(ref random) < 0.5f)
				grain = -grain;
			// Turns the tile's grain onto the photo's, and scales centimetres to the
			// photo's width (texture coordinates run 0-1 across it).
			float turn = (wood.GrainDown ? Mathf.Pi / 2.0f : 0.0f) - grain.Angle();
			Vector2 x = Vector2.FromAngle(turn) / wood.SizeCm;
			Vector2 y = new Vector2(-x.Y, x.X);
			Vector2 spot = new Vector2(NextRandom(ref random), NextRandom(ref random));
			Vector2 center = Average(tile.Corners);
			tile.WoodUv = new Transform2D(x, y, spot - x * center.X - y * center.Y);
			tile.WoodShade = 1.0f - WoodShadeSpread * NextRandom(ref random);
		}
	}

	// The way the grain runs on a tile with these corners, as a unit vector: along one
	// of its sides - always the same one of the two pairs, going by the tile's shape,
	// as when all the tiles are cut from planks alike - or along its long diagonal,
	// which joins its sharp corners.
	private Vector2 GrainDirection(Vector2[] corners) {
		Vector2 diagonal02 = corners[2] - corners[0], diagonal13 = corners[3] - corners[1];
		bool sharpAt0 = diagonal02.LengthSquared() >= diagonal13.LengthSquared();
		if (_grain == Grain.LongDiagonal)
			return (sharpAt0 ? diagonal02 : diagonal13).Normalized();
		int sharp = sharpAt0 ? 0 : 1;
		Vector2 next = corners[sharp + 1] - corners[sharp];
		Vector2 previous = corners[(sharp + 3) % 4] - corners[sharp];
		return (next.Cross(previous) > 0.0f ? next : previous).Normalized();
	}

	// A tile's own random numbers, from where it is in the pattern - snapped to a
	// twentieth of an edge (tiles' centers are over half an edge apart) so that the
	// rounding as the pattern is slid doesn't change them.
	private static uint Seed(Vector2 patternPoint) {
		uint x = (uint)Mathf.RoundToInt(patternPoint.X * 20.0f);
		uint y = (uint)Mathf.RoundToInt(patternPoint.Y * 20.0f);
		return Mix(x * 0x9E3779B1u ^ Mix(y + 0x632BE5ABu));
	}

	// A random number in [0, 1), moving `state` on.
	private static float NextRandom(ref uint state) {
		state = Mix(state + 0x9E3779B9u);
		return (state >> 8) / 16777216.0f;
	}

	// Scrambles the bits of a number (a hash finalizer).
	private static uint Mix(uint value) {
		value ^= value >> 16;
		value *= 0x7FEB352Du;
		value ^= value >> 15;
		value *= 0x846CA68Bu;
		value ^= value >> 16;
		return value;
	}

	// Straight from the file, which is kept as it is rather than imported (see
	// res://textures/wood/CREDITS.txt) - the planner makes its own textures from it.
	private static void LoadPhoto(Wood wood) {
		byte[] bytes = FileAccess.GetFileAsBytes(wood.Path);
		var photo = new Image();
		if (bytes.Length == 0 || photo.LoadJpgFromBuffer(bytes) != Error.Ok) {
			GD.PushWarning($"Room Planner: couldn't load the wood photo {wood.Path} - its tiles keep their plain color.");
			return;
		}
		photo.Convert(Image.Format.Rgb8);
		// The mipmaps are made once, here, and shaded along with the photo (see
		// Tinted) - near enough the same as making them from each shaded photo, and
		// quicker while a color is being dragged.
		photo.GenerateMipmaps();
		wood.Width = photo.GetWidth();
		wood.Height = photo.GetHeight();
		wood.Pixels = photo.GetData();
		wood.Counts = new[] { new long[256], new long[256], new long[256] };
		for (int i = 0; i < 3 * wood.Width * wood.Height; i += 3) {
			wood.Counts[0][wood.Pixels[i]]++;
			wood.Counts[1][wood.Pixels[i + 1]]++;
			wood.Counts[2][wood.Pixels[i + 2]]++;
		}
	}

	// Remakes a tile type's wood texture if its color has changed since it was made.
	private void UpdateWood(Wood wood, Color color) {
		if (wood.Pixels == null || (wood.Texture != null && wood.TextureColor == color))
			return;
		Image image = Tinted(wood, color);
		if (wood.Texture == null)
			wood.Texture = ImageTexture.CreateFromImage(image);
		else
			wood.Texture.Update(image);
		wood.TextureColor = color;
		QueueRedraw();
	}

	// The photo in another color: each channel scaled up or down until its average
	// is the color's, easing off towards white rather than clipping - like the same
	// wood stained darker or bleached lighter, its grain kept.
	private static Image Tinted(Wood wood, Color color) {
		double total = (double)wood.Width * wood.Height;
		var levels = new byte[3][];
		for (int channel = 0; channel < 3; channel++) {
			long[] counts = wood.Counts[channel];
			float Mean(float scale) {
				double sum = 0.0;
				for (int value = 0; value < 256; value++)
					sum += counts[value] * Shoulder(value / 255.0f * scale);
				return (float)(sum / total);
			}
			// The average only grows with the scale, so halve the range it's in
			// until it's found.
			float target = Mathf.Clamp(color[channel], 0.0f, 1.0f);
			float low = 0.0f, high = 64.0f;
			for (int step = 0; step < 32; step++) {
				float middle = (low + high) / 2.0f;
				if (Mean(middle) < target)
					low = middle;
				else
					high = middle;
			}
			float found = (low + high) / 2.0f;
			levels[channel] = new byte[256];
			for (int value = 0; value < 256; value++)
				levels[channel][value] = (byte)Mathf.RoundToInt(255.0f * Shoulder(value / 255.0f * found));
		}
		byte[] pixels = wood.Pixels;
		byte[] shaded = wood.Shaded ??= new byte[pixels.Length];
		byte[] red = levels[0], green = levels[1], blue = levels[2];
		for (int i = 0; i < pixels.Length; i += 3) {
			shaded[i] = red[pixels[i]];
			shaded[i + 1] = green[pixels[i + 1]];
			shaded[i + 2] = blue[pixels[i + 2]];
		}
		return Image.CreateFromData(wood.Width, wood.Height, true, Image.Format.Rgb8, shaded);
	}

	// Leaves a color value alone up to ShoulderStart, then eases it towards 1 without
	// ever getting there.
	private static float Shoulder(float value) =>
		value <= ShoulderStart ? value : ShoulderStart + (1.0f - ShoulderStart) * (1.0f - Mathf.Exp(-(value - ShoulderStart) / (1.0f - ShoulderStart)));

	// --- Hand fixes -----------------------------------------------------------------

	// Runs one change to the pattern - a click's fix, or one of the "try every" passes
	// - and keeps whatever it changed as a fix. `change` returns whether it did
	// anything.
	private void Fix(Func<bool> change) {
		var before = new (bool IsThin, Vector2[] Corners)[_board.Count];
		for (int i = 0; i < _board.Count; i++)
			before[i] = (_board[i].IsThin, (Vector2[])_board[i].Corners.Clone());
		if (!change())
			return;
		List<TileEdit> edits = RecordEdits(before);
		if (edits.Count > 0)
			_fixes.Add(edits);
		_vertices = PenroseTiling.BuildAdjacency(_board);
		Refresh();
	}

	// What a change did, as fixes: a tile that kept its place but was turned round is
	// a fix of its own; tiles that changed shape together only make sense as a group,
	// re-applied all at once or not at all.
	private List<TileEdit> RecordEdits((bool IsThin, Vector2[] Corners)[] before) {
		var turned = new List<int>();
		var reshaped = new List<int>();
		for (int i = 0; i < _board.Count; i++) {
			BoardTile tile = _board[i];
			if (tile.IsThin == before[i].IsThin && tile.Corners.SequenceEqual(before[i].Corners))
				continue;
			bool samePlace = tile.IsThin == before[i].IsThin && tile.Corners.All(before[i].Corners.Contains);
			(samePlace ? turned : reshaped).Add(i);
		}

		var edits = new List<TileEdit>();
		foreach (int id in turned)
			edits.Add(MakeEdit(new List<int> { id }, before));

		// Reshaped tiles that share a corner, before or after, belong together.
		var group = new Dictionary<int, int>();
		foreach (int id in reshaped)
			group[id] = id;
		int Root(int id) => group[id] == id ? id : group[id] = Root(group[id]);
		var cornerOwner = new Dictionary<Vector2, int>();
		foreach (int id in reshaped) {
			foreach (Vector2 corner in before[id].Corners.Concat(_board[id].Corners)) {
				if (cornerOwner.TryGetValue(corner, out int other))
					group[Root(id)] = Root(other);
				else
					cornerOwner[corner] = id;
			}
		}
		foreach (IGrouping<int, int> together in reshaped.GroupBy(Root))
			edits.Add(MakeEdit(together.ToList(), before));
		return edits;
	}

	private TileEdit MakeEdit(List<int> ids, (bool IsThin, Vector2[] Corners)[] before) => new TileEdit {
		OldCenters = ids.Select(id => ToPattern(Average(before[id].Corners))).ToArray(),
		NewThin = ids.Select(id => _board[id].IsThin).ToArray(),
		NewCorners = ids.Select(id => _board[id].Corners.Select(ToPattern).ToArray()).ToArray(),
	};

	// Re-applies every fix, oldest first, to a freshly generated pattern. Each finds
	// its tiles again by where their centers sit in the endless pattern, and is
	// skipped if they aren't all there (outside this stretch of it, say) - but kept,
	// for when they are again. New corners are put exactly on the corners already
	// there, so a fixed tile meets its neighbors edge to edge.
	private bool ApplyFixes() {
		if (_fixes.Count == 0)
			return false;
		var centers = new PointIndex<int>();
		var corners = new PointIndex<Vector2>();
		foreach (BoardTile tile in _board) {
			centers.Add(ToPattern(tile.Center), tile.Id);
			foreach (Vector2 corner in tile.Corners)
				corners.Add(ToPattern(corner), corner);
		}
		bool applied = false;
		foreach (List<TileEdit> fix in _fixes) {
			foreach (TileEdit edit in fix) {
				var ids = new int[edit.OldCenters.Length];
				bool found = true;
				for (int k = 0; k < ids.Length && found; k++)
					found = centers.TryFind(edit.OldCenters[k], out ids[k]);
				if (!found || ids.Distinct().Count() != ids.Length)
					continue;
				for (int k = 0; k < ids.Length; k++) {
					BoardTile tile = _board[ids[k]];
					centers.Remove(ToPattern(tile.Center), ids[k]);
					tile.IsThin = edit.NewThin[k];
					tile.Corners = edit.NewCorners[k].Select(p => corners.TryFind(p, out Vector2 existing) ? existing : corners.AddAndReturn(p, FromPattern(p))).ToArray();
					tile.Center = Average(tile.Corners);
					centers.Add(ToPattern(tile.Center), ids[k]);
				}
				applied = true;
			}
		}
		return applied;
	}

	// Points in pattern coordinates (tile edges as units), found again within a small
	// tolerance - no two distinct tile corners, or tile centers, are ever nearly that
	// close.
	private sealed class PointIndex<T> {
		private const float Cell = 0.25f;
		private const float Tolerance = 0.05f;
		private readonly Dictionary<(int, int), List<(Vector2 Point, T Value)>> _cells = new Dictionary<(int, int), List<(Vector2, T)>>();

		private static (int, int) CellOf(Vector2 p) => (Mathf.FloorToInt(p.X / Cell), Mathf.FloorToInt(p.Y / Cell));

		public void Add(Vector2 point, T value) {
			if (!_cells.TryGetValue(CellOf(point), out List<(Vector2, T)> entries))
				_cells[CellOf(point)] = entries = new List<(Vector2, T)>();
			entries.Add((point, value));
		}

		public T AddAndReturn(Vector2 point, T value) {
			Add(point, value);
			return value;
		}

		public void Remove(Vector2 point, T value) {
			if (_cells.TryGetValue(CellOf(point), out List<(Vector2 Point, T Value)> entries))
				entries.RemoveAll(e => EqualityComparer<T>.Default.Equals(e.Value, value) && e.Point.DistanceTo(point) < Tolerance);
		}

		public bool TryFind(Vector2 point, out T value) {
			(int cx, int cy) = CellOf(point);
			float best = Tolerance;
			value = default;
			bool found = false;
			for (int dy = -1; dy <= 1; dy++) {
				for (int dx = -1; dx <= 1; dx++) {
					if (!_cells.TryGetValue((cx + dx, cy + dy), out List<(Vector2 Point, T Value)> entries))
						continue;
					foreach ((Vector2 p, T v) in entries) {
						float d = p.DistanceTo(point);
						if (d < best) {
							best = d;
							value = v;
							found = true;
						}
					}
				}
			}
			return found;
		}
	}

	// Penrose View's left click: turns the tile round (180 degrees) - same shape, same
	// place, but its two decorated corners swap, and so do the rules its sides follow.
	private void TurnTileAt(Vector2 world) {
		int id = BoardTileAt(world);
		if (id < 0)
			return;
		Fix(() => {
			Vector2[] c = _board[id].Corners;
			_board[id].Corners = new[] { c[2], c[3], c[0], c[1] };
			return true;
		});
		ShowStatus($"Turned the tile round - {RuleBreakersOnShow()} tile(s) break the rules.");
	}

	// Penrose View's right click: rotates the circle of three tiles (two thin, one
	// thick) at one of the clicked tile's corners - re-lays them the other way round in
	// the hexagon they fill (see PenroseTiling.TryFlipCircleTriplet).
	private void RotateCircleAt(Vector2 world) {
		int id = BoardTileAt(world);
		if (id < 0)
			return;
		bool rotated = false;
		Fix(() => {
			foreach (int vertexId in _board[id].VertexIds) {
				if (PenroseTiling.TryFlipCircleTriplet(_board, _vertices, vertexId))
					return rotated = true;
			}
			return false;
		});
		ShowStatus(rotated
			? $"Rotated the circle - {RuleBreakersOnShow()} tile(s) break the rules."
			: "No circle of three tiles to rotate at that tile.");
	}

	// Penrose View's "try every" buttons, tried only where tiles break the rules (see
	// PenroseTiling.TryFlipAllCircleTriplets' onlyTouching).
	private void RunPass(Func<HashSet<int>, int> pass, string done) {
		HashSet<int> breakers = _ruleBreakers;
		int changed = 0;
		Fix(() => (changed = pass(breakers)) > 0);
		ShowStatus($"{string.Format(done, changed)} - {RuleBreakersOnShow()} tile(s) still break the rules.");
	}

	private void UndoFix() {
		if (_fixes.Count == 0)
			return;
		_fixes.RemoveAt(_fixes.Count - 1);
		_dirty = true;
		ShowStatus("Took back the last fix.");
	}

	// --- Drawing ------------------------------------------------------------------

	public override void _Draw() {
		float pixel = 1.0f / _camera.Zoom.X;
		Rect2 padded = PaddedRoom;
		DrawRect(padded.Grow(20000.0f), Background);
		DrawRect(padded, PaddingBackground);

		// What's outside the room is drawn faded: the off-cuts of cut tiles, and the
		// padding's tiles, which only show how the pattern carries on past the walls.
		foreach (FloorTile tile in _floor) {
			if (tile.Placement == Placement.Whole) {
				DrawPiece(tile, tile.Corners, 1.0f);
				continue;
			}
			DrawPiece(tile, tile.Corners, 0.28f);
			foreach (Vector2[] part in tile.InsideParts) {
				DrawPiece(tile, part, 1.0f);
				if (tile.IsSmallCut)
					DrawColoredPolygon(part, SmallCutTint);
			}
		}
		foreach (FloorTile tile in _floor)
			DrawClosed(tile.Corners, tile.Placement == Placement.Outside ? new Color(Joint, 0.4f) : Joint, -1.0f);

		if (_showRules) {
			foreach (FloorTile tile in _floor)
				DrawArcs(tile, pixel);
			foreach (FloorTile tile in _floor) {
				if (_ruleBreakers.Contains(tile.BoardId))
					DrawClosed(tile.Corners, RuleBreakerOutline, 3.0f * pixel);
			}
		}

		DrawRect(Room, Wall, false, 3.0f * pixel);
		DrawDimensions(pixel);

		if (_hovered >= 0)
			DrawClosed(_floor[_hovered].Corners, HoverOutline, 2.5f * pixel);
	}

	// Some or all of a tile - its wood, or with the wood hidden, its plain color.
	private void DrawPiece(FloorTile tile, Vector2[] points, float alpha) {
		Texture2D wood = _showWood ? (tile.IsThin ? _thinWood : _thickWood).Texture : null;
		if (wood == null) {
			DrawColoredPolygon(points, new Color(tile.IsThin ? _thinColor : _thickColor, alpha));
			return;
		}
		var uvs = new Vector2[points.Length];
		for (int i = 0; i < points.Length; i++)
			uvs[i] = tile.WoodUv * points[i];
		DrawPolygon(points, new[] { new Color(tile.WoodShade, tile.WoodShade, tile.WoodShade, alpha) }, uvs, wood);
	}

	// The matching-rule arcs, as drawn on the game's boards (see Main.DrawMatchingRuleArcs).
	private void DrawArcs(FloorTile tile, float pixel) {
		var instance = new PenroseTileInstance { Kind = tile.IsThin ? TileKind.Thin : TileKind.Thick, Corners = tile.Corners };
		foreach (ArcGeometry arc in PenroseTileRules.GetArcs(instance, _edge)) {
			float from = (arc.EndpointTowardPrev - arc.Center).Angle();
			float to = (arc.EndpointTowardNext - arc.Center).Angle();
			float sweep = Mathf.Wrap(to - from, -Mathf.Pi, Mathf.Pi);
			Color color = arc.Color == ArcColor.Red ? ArcRed : ArcBlue;
			if (tile.Placement == Placement.Outside)
				color.A *= 0.4f;
			DrawArc(arc.Center, arc.Radius, from, from + sweep, 12, color, 2.0f * pixel, true);
		}
	}

	private void DrawClosed(Vector2[] points, Color color, float width) {
		var closed = new Vector2[points.Length + 1];
		Array.Copy(points, closed, points.Length);
		closed[points.Length] = points[0];
		DrawPolyline(closed, color, width);
	}

	// The room's width along the top wall and its depth along the left one, sized to
	// stay readable at any zoom.
	private void DrawDimensions(float pixel) {
		Font font = ThemeDB.FallbackFont;
		int size = Mathf.Max(1, Mathf.RoundToInt(14.0f * pixel));
		float gap = 10.0f * pixel;
		Rect2 room = Room;
		DrawString(font, new Vector2(room.Position.X, room.Position.Y - gap), $"{_roomWidth:0.#} cm", HorizontalAlignment.Center, room.Size.X, size, Wall);
		DrawSetTransform(new Vector2(room.Position.X - gap, room.End.Y), -Mathf.Pi / 2.0f, Vector2.One);
		DrawString(font, Vector2.Zero, $"{_roomDepth:0.#} cm", HorizontalAlignment.Center, room.Size.Y, size, Wall);
		DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
	}

	// --- Input ----------------------------------------------------------------------

	// Left drag slides the pattern, right or middle drag pans, the wheel zooms - and
	// with the rules showing, a left click turns a tile round and a right click
	// rotates a circle, as in the game's Penrose View.
	public override void _UnhandledInput(InputEvent @event) {
		if (@event is InputEventMouseButton button) {
			if (button.Pressed && button.ButtonIndex == MouseButton.WheelUp) {
				ZoomAt(ZoomStep);
			}
			else if (button.Pressed && button.ButtonIndex == MouseButton.WheelDown) {
				ZoomAt(1.0f / ZoomStep);
			}
			else if (button.ButtonIndex is MouseButton.Left or MouseButton.Right or MouseButton.Middle) {
				if (button.Pressed) {
					_pressedButton = button.ButtonIndex;
					_pressPosition = button.Position;
					_pressMoved = false;
				}
				else if (button.ButtonIndex == _pressedButton) {
					if (!_pressMoved && _showRules) {
						if (button.ButtonIndex == MouseButton.Left)
							TurnTileAt(GetGlobalMousePosition());
						else if (button.ButtonIndex == MouseButton.Right)
							RotateCircleAt(GetGlobalMousePosition());
					}
					_pressedButton = MouseButton.None;
				}
			}
		}
		else if (@event is InputEventMouseMotion motion) {
			// A release over the panel never arrives here, so check the button too.
			if (_pressedButton != MouseButton.None && !Input.IsMouseButtonPressed(_pressedButton))
				_pressedButton = MouseButton.None;
			if (_pressedButton != MouseButton.None) {
				_pressMoved |= motion.Position.DistanceTo(_pressPosition) > ClickSlop;
				if (_pressMoved && _pressedButton == MouseButton.Left)
					SlidePattern(motion.Relative / _camera.Zoom);
				else if (_pressMoved)
					_camera.Position -= motion.Relative / _camera.Zoom;
			}
			UpdateHover();
		}
		else if (@event is InputEventKey key && key.Pressed && !key.Echo) {
			// While typing in a field, Escape just leaves the field.
			Control focused = GetViewport().GuiGetFocusOwner();
			if (key.Keycode == Key.Escape && focused != null)
				focused.ReleaseFocus();
			else if (key.Keycode == Key.Escape)
				GetTree().ChangeSceneToFile(TitleScenePath);
			else if (key.Keycode == Key.Z && key.CtrlPressed)
				UndoFix();
		}
	}

	// Moves the pattern by `delta` (world space) under the room, which stays put.
	private void SlidePattern(Vector2 delta) {
		_patternOffset -= delta.Rotated(-Mathf.DegToRad(_rotationDegrees));
		if (_patternOffset.Length() > MaxPatternOffset)
			_patternOffset = _patternOffset.Normalized() * MaxPatternOffset;
		_dirty = true;
	}

	private void ZoomAt(float factor) {
		Vector2 before = GetGlobalMousePosition();
		float zoom = Mathf.Clamp(_camera.Zoom.X * factor, MinZoom, MaxZoom);
		_camera.Zoom = new Vector2(zoom, zoom);
		_camera.Position += before - GetGlobalMousePosition();
		QueueRedraw(); // line widths and labels are kept a fixed size on screen
	}

	// Frames the padded room in the space left of the panel.
	private void FitView() {
		Vector2 view = GetViewportRect().Size;
		Vector2 free = new Vector2(view.X - PanelWidth, view.Y) - new Vector2(80.0f, 80.0f);
		Rect2 padded = PaddedRoom;
		float zoom = Mathf.Clamp(Mathf.Min(free.X / padded.Size.X, free.Y / padded.Size.Y), MinZoom, MaxZoom);
		_camera.Zoom = new Vector2(zoom, zoom);
		_camera.Position = padded.GetCenter() + new Vector2(PanelWidth / 2.0f / zoom, 0.0f);
		QueueRedraw();
	}

	private int FloorTileAt(Vector2 world) {
		for (int i = 0; i < _floor.Count; i++) {
			if (PolygonMath.Contains(_floor[i].Corners, world))
				return i;
		}
		return -1;
	}

	private int BoardTileAt(Vector2 world) {
		int floorIndex = FloorTileAt(world);
		return floorIndex < 0 ? -1 : _floor[floorIndex].BoardId;
	}

	private void UpdateHover() {
		int hovered = FloorTileAt(GetGlobalMousePosition());
		if (hovered != _hovered) {
			_hovered = hovered;
			QueueRedraw();
		}
		_hoverInfo.Text = hovered < 0 ? "" : Describe(_floor[hovered]);
	}

	private string Describe(FloorTile tile) {
		string kind = tile.IsThin ? "Thin rhombus" : "Thick rhombus";
		string where = tile.Placement switch {
			Placement.Whole => $"whole tile, {tile.Area:0} cm²",
			Placement.Cut => $"cut at the wall - {tile.InsideArea:0} of {tile.Area:0} cm² stays ({100.0f * tile.InsideArea / tile.Area:0}%){(tile.IsSmallCut ? ", a small cut" : "")}",
			_ => "outside the room",
		};
		string rules = _ruleBreakers.Contains(tile.BoardId) ? " Breaks the matching rules." : "";
		return $"{kind}: {where}.{rules}";
	}

	// --- Panel ----------------------------------------------------------------------

	private void BuildPanel() {
		_panelLayer = new CanvasLayer();
		AddChild(_panelLayer);
		var panel = new PanelContainer {
			AnchorLeft = 1.0f,
			AnchorRight = 1.0f,
			AnchorBottom = 1.0f,
			OffsetLeft = -PanelWidth,
		};
		_panelLayer.AddChild(panel);
		var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		panel.AddChild(scroll);
		var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		box.AddThemeConstantOverride("separation", 8);
		scroll.AddChild(box);

		AddHeading(box, "Room Planner", 22);
		AddNote(box, "A true Penrose floor of thick and thin rhombi - oak and walnut to start with, in any colors you like.");

		AddHeading(box, "Saved layouts", 16);
		HBoxContainer saveRow = AddButtonRow(box);
		_layoutNameField = new LineEdit {
			Text = _layoutName,
			PlaceholderText = "Name this layout",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			SizeFlagsStretchRatio = 2.5f,
		};
		_layoutNameField.TextSubmitted += _ => SaveLayout();
		saveRow.AddChild(_layoutNameField);
		AddButton(saveRow, "Save", SaveLayout);
		_layoutList = new OptionButton { ClipText = true, FocusMode = Control.FocusModeEnum.None };
		box.AddChild(_layoutList);
		HBoxContainer layoutButtons = AddButtonRow(box);
		_loadButton = AddButton(layoutButtons, "Load", LoadSelectedLayout);
		_deleteButton = AddButton(layoutButtons, "Delete", DeleteSelectedLayout);
		AddButton(layoutButtons, "Open folder", () => {
			DirAccess.MakeDirRecursiveAbsolute(LayoutsDir);
			OS.ShellOpen(ProjectSettings.GlobalizePath(LayoutsDir));
		});
		_layoutStatus = AddNote(box, "Keeps everything - room, tiles, where the pattern lies, every fix, the colors and the view - to load back exactly as it was.");
		ListLayouts();

		AddHeading(box, "Tiles", 16);
		GridContainer tileGrid = AddFieldGrid(box);
		AddNumberField(tileGrid, "Edge length", _edge, 5.0f, 200.0f, 0.5f, value => {
			_edge = value;
			UpdateShapeInfo();
			_dirty = true;
		});
		AddColorField(tileGrid, "Thick color", _thickColor, color => {
			_thickColor = color;
			_thickSwatch.Color = color;
			QueueRedraw();
		});
		AddColorField(tileGrid, "Thin color", _thinColor, color => {
			_thinColor = color;
			_thinSwatch.Color = color;
			QueueRedraw();
		});
		AddTextField(tileGrid, "Thick material", _thickMaterial, text => _thickMaterial = text);
		AddTextField(tileGrid, "Thin material", _thinMaterial, text => _thinMaterial = text);
		_shapeInfo = AddNote(box, "");
		UpdateShapeInfo();

		AddHeading(box, "Wood", 16);
		var showWood = new CheckBox { Text = "Show the wood", ButtonPressed = _showWood, FocusMode = Control.FocusModeEnum.None };
		showWood.Toggled += on => {
			_showWood = on;
			QueueRedraw();
		};
		box.AddChild(showWood);
		GridContainer woodGrid = AddFieldGrid(box);
		AddChoiceField(woodGrid, "Grain", new[] { "Along a pair of sides", "Along the long diagonal" }, (int)_grain, index => {
			_grain = (Grain)index;
			LayWood();
			QueueRedraw();
		});
		AddNote(box, _thickWood.Pixels != null && _thinWood.Pixels != null
			? "Photos of real oak (thick tiles) and walnut (thin ones), shaded to the colors above. Grain along a pair of sides is how tiles cut from a plank come out."
			: "The wood photos (res://textures/wood) couldn't be loaded - the tiles show their plain colors.");

		AddHeading(box, "Room", 16);
		GridContainer roomGrid = AddFieldGrid(box);
		AddNumberField(roomGrid, "Width", _roomWidth, 20.0f, 5000.0f, 1.0f, value => ChangeRoom(() => _roomWidth = value));
		AddNumberField(roomGrid, "Depth", _roomDepth, 20.0f, 5000.0f, 1.0f, value => ChangeRoom(() => _roomDepth = value));
		AddNumberField(roomGrid, "Padding", _padding, 0.0f, 500.0f, 1.0f, value => ChangeRoom(() => _padding = value));

		AddHeading(box, "Pattern", 16);
		_rotationLabel = AddNote(box, "");
		_rotationSlider = new HSlider {
			MinValue = 0.0,
			MaxValue = 360.0,
			Step = 0.5,
			Value = _rotationDegrees,
			FocusMode = Control.FocusModeEnum.None,
		};
		_rotationSlider.ValueChanged += value => {
			_rotationDegrees = (float)value;
			UpdateRotationLabel();
			_dirty = true;
		};
		box.AddChild(_rotationSlider);
		UpdateRotationLabel();
		HBoxContainer patternButtons = AddButtonRow(box);
		AddButton(patternButtons, "Reset pattern", () => {
			_patternOffset = Vector2.Zero;
			_rotationSlider.Value = 0.0;
			_dirty = true;
		});
		AddButton(patternButtons, "Fit view", FitView);
		AddNote(box, "Drag with the left mouse button to slide the pattern under the room. Right or middle drag pans, the wheel zooms.");

		AddHeading(box, "Matching rules", 16);
		var showRules = new CheckBox { Text = "Show the rules", ButtonPressed = _showRules, FocusMode = Control.FocusModeEnum.None };
		showRules.Toggled += on => {
			_showRules = on;
			UpdateRuleInfo();
			QueueRedraw();
		};
		box.AddChild(showRules);
		_ruleInfo = AddNote(box, "");
		AddNote(box, "Red arcs only ever meet red, and blue only blue. Tiles outlined yellow break that. With the rules showing, left-click a tile to turn it round, right-click to rotate the circle of three tiles at it - or let the buttons try every such fix. Ctrl+Z takes one back.");
		HBoxContainer passes = AddButtonRow(box);
		AddButton(passes, "Flip tiles", () => RunPass(breakers => PenroseTiling.TryFlipAllSingleTiles(_board, _edge, breakers), "Turned {0} tile(s)"));
		AddButton(passes, "Flip stars", () => RunPass(breakers => PenroseTiling.TryFlipAllStarsInsideOut(_board, _vertices, _edge, breakers), "Turned {0} star(s)"));
		AddButton(passes, "Rotate circles", () => RunPass(breakers => PenroseTiling.TryFlipAllCircleTriplets(_board, _vertices, _edge, breakers), "Rotated {0} circle(s)"));
		HBoxContainer undoButtons = AddButtonRow(box);
		AddButton(undoButtons, "Undo fix", UndoFix);
		AddButton(undoButtons, "Undo all fixes", () => {
			_fixes.Clear();
			_dirty = true;
			ShowStatus("Took back every fix.");
		});
		_status = AddNote(box, "");

		AddHeading(box, "Tiles needed", 16);
		var counts = new GridContainer { Columns = 4 };
		counts.AddThemeConstantOverride("h_separation", 14);
		box.AddChild(counts);
		foreach (string header in new[] { "", "Whole", "Cut", "Total" })
			counts.AddChild(new Label { Text = header });
		foreach (string row in new[] { "Thick", "Thin", "All" }) {
			var name = new HBoxContainer();
			name.AddThemeConstantOverride("separation", 6);
			if (row != "All") {
				var swatch = new ColorRect {
					Color = row == "Thick" ? _thickColor : _thinColor,
					CustomMinimumSize = new Vector2(14.0f, 14.0f),
					SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
				};
				name.AddChild(swatch);
				if (row == "Thick")
					_thickSwatch = swatch;
				else
					_thinSwatch = swatch;
			}
			name.AddChild(new Label { Text = row });
			counts.AddChild(name);
			foreach (string column in new[] { "Whole", "Cut", "Total" }) {
				var label = new Label { HorizontalAlignment = HorizontalAlignment.Right };
				counts.AddChild(label);
				_countLabels[$"{row}{column}"] = label;
			}
		}
		_ratioInfo = new Label();
		box.AddChild(_ratioInfo);
		_summary = AddNote(box, "");
		AddButton(box, "Export plan + shopping data", ExportPlan);
		_exportStatus = AddNote(box, "Copies the shopping data to the clipboard - ready to paste into an AI prompt - and saves it with the full layout.");

		_hoverInfo = AddNote(box, "");
		_hoverInfo.AddThemeColorOverride("font_color", HoverOutline);

		AddButton(box, "Back to Title", () => GetTree().ChangeSceneToFile(TitleScenePath));
	}

	private void ChangeRoom(Action change) {
		change();
		_dirty = true;
		FitView();
	}

	private void UpdateShapeInfo() {
		// A rhombus's height - the distance between its parallel sides - is its edge
		// times the sine of its corner angle.
		float thickHeight = _edge * Mathf.Sin(Mathf.DegToRad(72.0f));
		float thinHeight = _edge * Mathf.Sin(Mathf.DegToRad(36.0f));
		_shapeInfo.Text = $"Thick: 72°/108°, height {thickHeight:0.0} cm, {_edge * thickHeight:0} cm²\nThin: 36°/144°, height {thinHeight:0.0} cm, {_edge * thinHeight:0} cm²";
	}

	private void UpdateRotationLabel() => _rotationLabel.Text = $"Rotation: {_rotationDegrees:0.0}°";

	// Rule-breaking tiles that are on show - on the floor or in the padding. Ones
	// further out, in the margin the pattern is generated with, don't count.
	private int RuleBreakersOnShow() {
		int count = 0;
		foreach (FloorTile tile in _floor) {
			if (_ruleBreakers.Contains(tile.BoardId))
				count++;
		}
		return count;
	}

	private void UpdateRuleInfo() {
		if (_tooManyTiles) {
			_ruleInfo.Text = "";
			return;
		}
		int onFloor = 0, inPadding = 0;
		foreach (FloorTile tile in _floor) {
			if (!_ruleBreakers.Contains(tile.BoardId))
				continue;
			if (tile.Placement == Placement.Outside)
				inPadding++;
			else
				onFloor++;
		}
		string fixes = _fixes.Count == 0 ? "" : $" {_fixes.Count} fix(es) applied.";
		_ruleInfo.Text = onFloor + inPadding == 0
			? $"Every tile obeys the matching rules.{fixes}"
			: $"{onFloor + inPadding} tile(s) break the rules: {onFloor} on the floor, {inPadding} in the padding.{fixes}";
	}

	private void ShowStatus(string text) => _status.Text = text;

	private void UpdateCounts() {
		int Count(bool thin, Placement placement) {
			int n = 0;
			foreach (FloorTile tile in _floor) {
				if (tile.IsThin == thin && tile.Placement == placement)
					n++;
			}
			return n;
		}
		int thickWhole = Count(false, Placement.Whole), thickCut = Count(false, Placement.Cut);
		int thinWhole = Count(true, Placement.Whole), thinCut = Count(true, Placement.Cut);
		void Row(string row, int whole, int cut) {
			_countLabels[$"{row}Whole"].Text = whole.ToString();
			_countLabels[$"{row}Cut"].Text = cut.ToString();
			_countLabels[$"{row}Total"].Text = (whole + cut).ToString();
		}
		Row("Thick", thickWhole, thickCut);
		Row("Thin", thinWhole, thinCut);
		Row("All", thickWhole + thinWhole, thickCut + thinCut);
		int thickTotal = thickWhole + thickCut, thinTotal = thinWhole + thinCut;
		_ratioInfo.Text = thinTotal > 0 ? $"Thick : thin = {(float)thickTotal / thinTotal:0.00} : 1 by count" : "";
		_ratioInfo.Visible = thinTotal > 0;

		if (_tooManyTiles) {
			_summary.Text = $"Too many tiles to lay out (over {MaxTiles}) - try bigger tiles or a smaller room.";
			return;
		}
		int smallCuts = 0;
		float thickLaid = 0.0f, thinLaid = 0.0f;
		foreach (FloorTile tile in _floor) {
			if (tile.IsSmallCut)
				smallCuts++;
			if (tile.IsThin)
				thinLaid += tile.InsideArea;
			else
				thickLaid += tile.InsideArea;
		}
		// Thick tiles are the golden ratio times as big as thin ones, so over a large
		// floor - where they outnumber thin ones by the golden ratio - they cover its
		// square times the area.
		float phi = (1.0f + Mathf.Sqrt(5.0f)) / 2.0f;
		string areaRatio = thinLaid > 0.0f ? $" - {thickLaid / thinLaid:0.00} : 1 by area" : "";
		_summary.Text = $"Floor {Room.Area / 10000.0f:0.00} m²: thick {thickLaid / 10000.0f:0.00} m², thin {thinLaid / 10000.0f:0.00} m²{areaRatio}.\n"
			+ $"On a big Penrose floor thick : thin tends to the golden ratio, {phi:0.000} : 1 ({phi * phi:0.000} : 1 by area).\n"
			+ $"Small cuts (under {SmallCutShare * 100.0f:0}% of a tile, shown red): {smallCuts}.\n"
			+ "Every cut piece is counted as a whole tile; off-cuts aren't reused.";
	}

	private static void AddHeading(VBoxContainer box, string text, int size) {
		var label = new Label { Text = text };
		label.AddThemeFontSizeOverride("font_size", size);
		box.AddChild(label);
	}

	private static Label AddNote(VBoxContainer box, string text) {
		var label = new Label {
			Text = text,
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			CustomMinimumSize = new Vector2(PanelWidth - 40.0f, 0.0f),
		};
		label.AddThemeFontSizeOverride("font_size", 12);
		label.AddThemeColorOverride("font_color", new Color(0.75f, 0.75f, 0.82f));
		box.AddChild(label);
		return label;
	}

	private static GridContainer AddFieldGrid(VBoxContainer box) {
		var grid = new GridContainer { Columns = 2 };
		grid.AddThemeConstantOverride("h_separation", 12);
		box.AddChild(grid);
		return grid;
	}

	private static HBoxContainer AddButtonRow(VBoxContainer box) {
		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 8);
		box.AddChild(row);
		return row;
	}

	private static void AddNumberField(GridContainer grid, string label, float value, float min, float max, float step, Action<float> changed) {
		grid.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(100.0f, 0.0f) });
		var spin = new SpinBox {
			MinValue = min,
			MaxValue = max,
			Step = step,
			Value = value,
			Suffix = "cm",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		spin.ValueChanged += v => changed((float)v);
		grid.AddChild(spin);
	}

	private static void AddTextField(GridContainer grid, string label, string value, Action<string> changed) {
		grid.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(100.0f, 0.0f) });
		var field = new LineEdit { Text = value, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		field.TextChanged += text => changed(text.Trim());
		grid.AddChild(field);
	}

	private static void AddChoiceField(GridContainer grid, string label, string[] choices, int selected, Action<int> changed) {
		grid.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(100.0f, 0.0f) });
		var options = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, FocusMode = Control.FocusModeEnum.None };
		foreach (string choice in choices)
			options.AddItem(choice);
		options.Selected = selected;
		options.ItemSelected += index => changed((int)index);
		grid.AddChild(options);
	}

	private static void AddColorField(GridContainer grid, string label, Color value, Action<Color> changed) {
		grid.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(100.0f, 0.0f) });
		var picker = new ColorPickerButton {
			Color = value,
			EditAlpha = false,
			CustomMinimumSize = new Vector2(0.0f, 28.0f),
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		picker.ColorChanged += color => changed(color);
		grid.AddChild(picker);
	}

	private static Button AddButton(Container parent, string text, Action pressed) {
		var button = new Button {
			Text = text,
			CustomMinimumSize = new Vector2(0.0f, 32.0f),
			SizeFlagsHorizontal = parent is HBoxContainer ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
		};
		button.Pressed += pressed;
		parent.AddChild(button);
		return button;
	}

	// --- Export ---------------------------------------------------------------------

	// One tile type's numbers on the floor (the padding doesn't count).
	private sealed class TypeTotals {
		public int Whole;
		public int Cut;
		public int SmallCuts;
		public float LaidArea; // cm² of floor its tiles cover
		public int ToBuy => Whole + Cut;
	}

	private TypeTotals Totals(bool thin) {
		var totals = new TypeTotals();
		foreach (FloorTile tile in _floor) {
			if (tile.IsThin != thin || tile.Placement == Placement.Outside)
				continue;
			if (tile.Placement == Placement.Whole)
				totals.Whole++;
			else
				totals.Cut++;
			if (tile.IsSmallCut)
				totals.SmallCuts++;
			totals.LaidArea += tile.InsideArea;
		}
		return totals;
	}

	private static float AcuteAngle(bool thin) => thin ? 36.0f : 72.0f;

	private float TileArea(bool thin) => _edge * _edge * Mathf.Sin(Mathf.DegToRad(AcuteAngle(thin)));

	private string[] Assumptions() => new[] {
		"Every tile that has to be cut is counted as one whole tile to buy; off-cuts are not reused anywhere else.",
		"No spare tiles and no allowance for breakage or cutting mistakes are included.",
		"Tiles are cut exactly at the wall lines: no expansion gap, skirting or joint width is modeled.",
		FormattableString.Invariant($"A small cut keeps less than {SmallCutShare * 100.0f:0}% of its tile - fiddly to cut and easy to break."),
		"Across a large Penrose floor thick and thin tiles occur in the golden ratio (about 1.618 : 1); one room deviates a little from it.",
	};

	// The export button: the plan's shopping data as Markdown - a short explanation,
	// tables, the assumptions behind the counts, and the same data again as JSON -
	// copied to the clipboard and saved, next to a JSON file with every tile of the
	// layout. Written to be read by people and handed to an AI alike: every number
	// says its unit, and numbers always use a decimal point.
	private void ExportPlan() {
		if (_tooManyTiles || _floor.Count == 0) {
			_exportStatus.Text = "Nothing to export - no tiles are laid.";
			return;
		}
		string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
		string markdown = ShoppingMarkdown(PlanData(withLayout: false));
		string layout = ToJson(PlanData(withLayout: true));
		DirAccess.MakeDirRecursiveAbsolute(ExportDir);
		if (!WriteText($"{ExportDir}/room_plan_{stamp}.md", markdown) || !WriteText($"{ExportDir}/room_plan_{stamp}_layout.json", layout)) {
			_exportStatus.Text = $"Export failed: {FileAccess.GetOpenError()}";
			return;
		}
		DisplayServer.ClipboardSet(markdown);
		_exportStatus.Text = $"Shopping data copied to the clipboard, and saved in {ProjectSettings.GlobalizePath(ExportDir)}: room_plan_{stamp}.md (shopping data) and room_plan_{stamp}_layout.json (every tile).";
	}

	private static bool WriteText(string path, string text) {
		FileAccess file = FileAccess.Open(path, FileAccess.ModeFlags.Write);
		if (file == null)
			return false;
		file.StoreString(text);
		file.Close();
		return true;
	}

	private static double Round(float value, int digits) => Math.Round(value, digits);

	private Godot.Collections.Dictionary PlanData(bool withLayout) {
		TypeTotals thick = Totals(false), thin = Totals(true);
		float bought = thick.ToBuy * TileArea(false) + thin.ToBuy * TileArea(true);
		float laid = thick.LaidArea + thin.LaidArea;
		int breakersOnFloor = _floor.Count(tile => tile.Placement != Placement.Outside && _ruleBreakers.Contains(tile.BoardId));
		var data = new Godot.Collections.Dictionary {
			{ "about", "A floor plan from the Room Planner in Squidy Defence: a rectangular room tiled with a true Penrose rhombus tiling (P3) of two tile types. For a shopping list use tile_types (what each tile is, and how many to buy) and totals; cut_pieces lists every tile that has to be cut to fit along the walls." },
			{ "exported_at", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) },
			{ "units", new Godot.Collections.Dictionary {
				{ "length", "cm" },
				{ "area", "m² for keys ending in _m2, cm² for keys ending in _cm2" },
				{ "angle", "degrees" },
				{ "coordinates", "cm from the room's top-left corner as drawn in the planner: x along the width, y along the depth" },
			} },
			{ "room", new Godot.Collections.Dictionary {
				{ "width_cm", Round(_roomWidth, 1) },
				{ "depth_cm", Round(_roomDepth, 1) },
				{ "floor_area_m2", Round(Room.Area / 10000.0f, 3) },
			} },
			{ "layout", new Godot.Collections.Dictionary {
				{ "pattern", "true Penrose rhombus tiling (P3), every tile edge to edge" },
				{ "tile_edge_cm", Round(_edge, 2) },
				{ "pattern_rotation_deg", Round(_rotationDegrees, 1) },
				{ "pattern_offset_cm", new Godot.Collections.Array { Round(_patternOffset.X, 2), Round(_patternOffset.Y, 2) } },
			} },
			{ "tile_types", new Godot.Collections.Array { TypeData(false, thick), TypeData(true, thin) } },
			{ "totals", new Godot.Collections.Dictionary {
				{ "whole_tiles", thick.Whole + thin.Whole },
				{ "tiles_to_cut", thick.Cut + thin.Cut },
				{ "tiles_to_buy", thick.ToBuy + thin.ToBuy },
				{ "small_cuts", thick.SmallCuts + thin.SmallCuts },
				{ "floor_area_covered_m2", Round(laid / 10000.0f, 3) },
				{ "tile_area_bought_m2", Round(bought / 10000.0f, 3) },
				{ "offcut_waste_m2", Round((bought - laid) / 10000.0f, 3) },
				{ "offcut_waste_share", Round((bought - laid) / bought, 3) },
			} },
			{ "matching_rules", new Godot.Collections.Dictionary {
				{ "tiles_breaking_rules_on_floor", breakersOnFloor },
				{ "hand_fixes", _fixes.Count },
				{ "note", "Only matters if the matching rules' decorative arcs are reproduced on the tiles (as inlays, say); plain tiles don't show them." },
			} },
			{ "assumptions", new Godot.Collections.Array(Assumptions().Select(text => Variant.From(text))) },
			{ "cut_pieces", CutPiecesData() },
		};
		if (withLayout)
			data["floor_tiles"] = FloorTilesData();
		return data;
	}

	private Godot.Collections.Dictionary TypeData(bool thin, TypeTotals totals) {
		float acute = AcuteAngle(thin);
		float area = TileArea(thin);
		return new Godot.Collections.Dictionary {
			{ "id", thin ? "thin" : "thick" },
			{ "material", thin ? _thinMaterial : _thickMaterial },
			{ "color_hex", "#" + (thin ? _thinColor : _thickColor).ToHtml(false).ToUpperInvariant() },
			{ "shape", "rhombus" },
			{ "edge_cm", Round(_edge, 2) },
			{ "angles_deg", new Godot.Collections.Array { (int)acute, (int)(180.0f - acute) } },
			{ "height_cm", Round(_edge * Mathf.Sin(Mathf.DegToRad(acute)), 2) },
			{ "long_diagonal_cm", Round(2.0f * _edge * Mathf.Cos(Mathf.DegToRad(acute / 2.0f)), 2) },
			{ "short_diagonal_cm", Round(2.0f * _edge * Mathf.Sin(Mathf.DegToRad(acute / 2.0f)), 2) },
			{ "area_cm2", Round(area, 1) },
			{ "whole_tiles", totals.Whole },
			{ "tiles_to_cut", totals.Cut },
			{ "tiles_to_buy", totals.ToBuy },
			{ "small_cuts", totals.SmallCuts },
			{ "floor_area_covered_m2", Round(totals.LaidArea / 10000.0f, 3) },
			{ "tile_area_bought_m2", Round(totals.ToBuy * area / 10000.0f, 3) },
			{ "offcut_waste_m2", Round((totals.ToBuy * area - totals.LaidArea) / 10000.0f, 3) },
		};
	}

	private Godot.Collections.Array CutPiecesData() {
		var pieces = new Godot.Collections.Array();
		foreach (FloorTile tile in _floor) {
			if (tile.Placement != Placement.Cut)
				continue;
			pieces.Add(new Godot.Collections.Dictionary {
				{ "tile_type", tile.IsThin ? "thin" : "thick" },
				{ "kept_area_cm2", Round(tile.InsideArea, 1) },
				{ "kept_share", Round(tile.InsideArea / tile.Area, 3) },
				{ "small_cut", tile.IsSmallCut },
				{ "walls", WallsTouched(tile) },
				{ "kept_shape_cm", PolygonsData(tile.InsideParts) },
			});
		}
		return pieces;
	}

	private Godot.Collections.Array FloorTilesData() {
		var tiles = new Godot.Collections.Array();
		foreach (FloorTile tile in _floor) {
			if (tile.Placement == Placement.Outside)
				continue;
			var data = new Godot.Collections.Dictionary {
				{ "tile_type", tile.IsThin ? "thin" : "thick" },
				{ "placement", tile.Placement == Placement.Whole ? "whole" : "cut" },
				{ "corners_cm", PointsData(tile.Corners) },
			};
			if (tile.Placement == Placement.Cut)
				data["kept_shape_cm"] = PolygonsData(tile.InsideParts);
			data["breaks_matching_rules"] = _ruleBreakers.Contains(tile.BoardId);
			tiles.Add(data);
		}
		return tiles;
	}

	// Which walls a cut piece meets - named as the room is drawn in the planner.
	private Godot.Collections.Array WallsTouched(FloorTile tile) {
		var walls = new List<string>();
		void Check(bool touches, string wall) {
			if (touches && !walls.Contains(wall))
				walls.Add(wall);
		}
		foreach (Vector2[] part in tile.InsideParts) {
			foreach (Vector2 p in part) {
				Check(Mathf.Abs(p.Y) < 0.05f, "top");
				Check(Mathf.Abs(p.X - _roomWidth) < 0.05f, "right");
				Check(Mathf.Abs(p.Y - _roomDepth) < 0.05f, "bottom");
				Check(Mathf.Abs(p.X) < 0.05f, "left");
			}
		}
		return new Godot.Collections.Array(walls.Select(wall => Variant.From(wall)));
	}

	private static Godot.Collections.Array PolygonsData(Vector2[][] polygons) =>
		new Godot.Collections.Array(polygons.Select(polygon => Variant.From(PointsData(polygon))));

	private static Godot.Collections.Array PointsData(Vector2[] points) =>
		new Godot.Collections.Array(points.Select(p => Variant.From(new Godot.Collections.Array { Round(p.X, 1), Round(p.Y, 1) })));

	private string ShoppingMarkdown(Godot.Collections.Dictionary data) {
		TypeTotals thick = Totals(false), thin = Totals(true);
		string Text(FormattableString text) => FormattableString.Invariant(text);
		string TypeName(bool isThin) => isThin ? $"Thin rhombus ({_thinMaterial})" : $"Thick rhombus ({_thickMaterial})";
		var md = new StringBuilder();
		md.AppendLine("# Penrose floor - plan and shopping data");
		md.AppendLine();
		md.AppendLine(Text($"Exported from the Room Planner (Squidy Defence) on {DateTime.Now:yyyy-MM-dd HH:mm}. Lengths in cm, areas in m² unless marked cm², angles in degrees."));
		md.AppendLine();
		md.AppendLine("## Room");
		md.AppendLine();
		md.AppendLine(Text($"- {_roomWidth:0.#} × {_roomDepth:0.#} cm, floor area {Room.Area / 10000.0f:0.00} m²."));
		md.AppendLine(Text($"- Tiled with a true Penrose rhombus tiling (P3): two rhombus tile types with {_edge:0.#} cm edges, laid edge to edge."));
		md.AppendLine();
		md.AppendLine("## Tile types");
		md.AppendLine();
		md.AppendLine("| Tile | Material | Color | Angles | Height | Diagonals (long × short) | Area each |");
		md.AppendLine("|---|---|---|---|---|---|---|");
		foreach (bool isThin in new[] { false, true }) {
			float acute = AcuteAngle(isThin);
			float height = _edge * Mathf.Sin(Mathf.DegToRad(acute));
			float longDiagonal = 2.0f * _edge * Mathf.Cos(Mathf.DegToRad(acute / 2.0f));
			float shortDiagonal = 2.0f * _edge * Mathf.Sin(Mathf.DegToRad(acute / 2.0f));
			string color = "#" + (isThin ? _thinColor : _thickColor).ToHtml(false).ToUpperInvariant();
			md.AppendLine(Text($"| {(isThin ? "Thin rhombus" : "Thick rhombus")} | {(isThin ? _thinMaterial : _thickMaterial)} | {color} | {acute:0}° / {180.0f - acute:0}° | {height:0.00} cm | {longDiagonal:0.00} × {shortDiagonal:0.00} cm | {TileArea(isThin):0.0} cm² |"));
		}
		md.AppendLine();
		md.AppendLine("## Quantities");
		md.AppendLine();
		md.AppendLine("| Tile | Whole tiles | Tiles to cut | Tiles to buy | Floor covered | Tile area bought | Off-cut waste | Small cuts |");
		md.AppendLine("|---|---|---|---|---|---|---|---|");
		foreach (bool isThin in new[] { false, true }) {
			TypeTotals t = isThin ? thin : thick;
			float bought = t.ToBuy * TileArea(isThin);
			md.AppendLine(Text($"| {TypeName(isThin)} | {t.Whole} | {t.Cut} | **{t.ToBuy}** | {t.LaidArea / 10000.0f:0.00} m² | {bought / 10000.0f:0.00} m² | {(bought - t.LaidArea) / 10000.0f:0.00} m² | {t.SmallCuts} |"));
		}
		float allBought = thick.ToBuy * TileArea(false) + thin.ToBuy * TileArea(true);
		float allLaid = thick.LaidArea + thin.LaidArea;
		md.AppendLine(Text($"| All | {thick.Whole + thin.Whole} | {thick.Cut + thin.Cut} | **{thick.ToBuy + thin.ToBuy}** | {allLaid / 10000.0f:0.00} m² | {allBought / 10000.0f:0.00} m² | {(allBought - allLaid) / 10000.0f:0.00} m² | {thick.SmallCuts + thin.SmallCuts} |"));
		md.AppendLine();
		md.AppendLine("## Assumptions");
		md.AppendLine();
		foreach (string assumption in Assumptions())
			md.AppendLine($"- {assumption}");
		md.AppendLine();
		md.AppendLine("## Cut pieces");
		md.AppendLine();
		md.AppendLine(Text($"{thick.Cut + thin.Cut} tiles have to be cut to fit along the walls. Each is listed in `cut_pieces` in the data below: its tile type, how much of it stays on the floor, which walls it meets, and the shape that stays - corners in cm from the room's top-left corner as drawn, x along the {_roomWidth:0.#} cm width and y along the {_roomDepth:0.#} cm depth."));
		md.AppendLine();
		md.AppendLine("## Data");
		md.AppendLine();
		md.AppendLine("```json");
		md.AppendLine(ToJson(data));
		md.AppendLine("```");
		return md.ToString();
	}

	// JSON laid out to read: one key per line, but a list of numbers (a point, a
	// shape) and a small record in a list (a cut piece, a tile) each on one line - so
	// hundreds of them stay hundreds of lines, rather than thousands of lines of single
	// coordinates, as Godot's own indented output would have it.
	private static string ToJson(Variant value) {
		var json = new StringBuilder();
		WriteJson(json, value, "", inList: false);
		return json.ToString();
	}

	private const int OneLineRecordLength = 240;

	private static void WriteJson(StringBuilder json, Variant value, string indent, bool inList) {
		string compact = Json.Stringify(value, "", false);
		bool oneLine = value.VariantType switch {
			Variant.Type.Dictionary => inList && compact.Length <= OneLineRecordLength && !value.AsGodotDictionary().Values.Any(HasDictionary),
			Variant.Type.Array => IsNumeric(value) || (compact.Length <= 100 && !HasDictionary(value)),
			_ => true,
		};
		if (oneLine) {
			json.Append(compact);
			return;
		}
		string inner = indent + "  ";
		if (value.VariantType == Variant.Type.Dictionary) {
			Godot.Collections.Dictionary dictionary = value.AsGodotDictionary();
			json.Append("{\n");
			int written = 0;
			foreach (KeyValuePair<Variant, Variant> entry in dictionary) {
				json.Append(inner).Append(Json.Stringify(entry.Key)).Append(": ");
				WriteJson(json, entry.Value, inner, inList: false);
				json.Append(++written < dictionary.Count ? ",\n" : "\n");
			}
			json.Append(indent).Append('}');
		}
		else {
			Godot.Collections.Array array = value.AsGodotArray();
			json.Append("[\n");
			for (int i = 0; i < array.Count; i++) {
				json.Append(inner);
				WriteJson(json, array[i], inner, inList: true);
				json.Append(i + 1 < array.Count ? ",\n" : "\n");
			}
			json.Append(indent).Append(']');
		}
	}

	// A number, or a list of them to any depth - a point, or a shape.
	private static bool IsNumeric(Variant value) => value.VariantType switch {
		Variant.Type.Int or Variant.Type.Float => true,
		Variant.Type.Array => value.AsGodotArray().All(IsNumeric),
		_ => false,
	};

	private static bool HasDictionary(Variant value) => value.VariantType switch {
		Variant.Type.Dictionary => true,
		Variant.Type.Array => value.AsGodotArray().Any(HasDictionary),
		_ => false,
	};

	// --- Settings -------------------------------------------------------------------

	private void LoadSettings() {
		var config = new ConfigFile();
		if (config.Load(ConfigPath) != Error.Ok)
			return;
		ReadState(config);
		_layoutName = (string)config.GetValue("layout", "name", _layoutName);
	}

	private void SaveSettings() {
		var config = new ConfigFile();
		WriteState(config);
		config.SetValue("layout", "name", _layoutName);
		config.Save(ConfigPath);
	}

	// Takes on a plan as WriteState writes it; anything missing keeps its value.
	private void ReadState(ConfigFile config) {
		_edge = (float)config.GetValue("room", "edge", _edge);
		_roomWidth = (float)config.GetValue("room", "width", _roomWidth);
		_roomDepth = (float)config.GetValue("room", "depth", _roomDepth);
		_padding = (float)config.GetValue("room", "padding", _padding);
		_rotationDegrees = (float)config.GetValue("pattern", "rotation", _rotationDegrees);
		_patternOffset = (Vector2)config.GetValue("pattern", "offset", _patternOffset);
		_thickColor = (Color)config.GetValue("colors", "thick", _thickColor);
		_thinColor = (Color)config.GetValue("colors", "thin", _thinColor);
		_thickMaterial = (string)config.GetValue("materials", "thick", _thickMaterial);
		_thinMaterial = (string)config.GetValue("materials", "thin", _thinMaterial);
		_showRules = (bool)config.GetValue("rules", "show", _showRules);
		_showWood = (bool)config.GetValue("wood", "show", _showWood);
		string grain = (string)config.GetValue("wood", "grain_along", _grain == Grain.Sides ? "sides" : "long_diagonal");
		_grain = grain == "long_diagonal" ? Grain.LongDiagonal : Grain.Sides;
		_fixes.Clear();
		foreach (Variant fixData in config.GetValue("rules", "fixes", new Godot.Collections.Array()).AsGodotArray()) {
			var fix = new List<TileEdit>();
			foreach (Variant editData in fixData.AsGodotArray()) {
				Godot.Collections.Dictionary data = editData.AsGodotDictionary();
				Vector2[] old = data["old"].AsVector2Array();
				byte[] thin = data["thin"].AsByteArray();
				Vector2[] corners = data["new"].AsVector2Array();
				if (thin.Length != old.Length || corners.Length != old.Length * 4)
					continue;
				fix.Add(new TileEdit {
					OldCenters = old,
					NewThin = thin.Select(b => b != 0).ToArray(),
					NewCorners = Enumerable.Range(0, old.Length).Select(i => corners.Skip(4 * i).Take(4).ToArray()).ToArray(),
				});
			}
			if (fix.Count > 0)
				_fixes.Add(fix);
		}
	}

	// Everything that makes the plan what it is - all of it, so that a saved layout
	// comes back exactly.
	private void WriteState(ConfigFile config) {
		config.SetValue("room", "edge", _edge);
		config.SetValue("room", "width", _roomWidth);
		config.SetValue("room", "depth", _roomDepth);
		config.SetValue("room", "padding", _padding);
		config.SetValue("pattern", "rotation", _rotationDegrees);
		config.SetValue("pattern", "offset", _patternOffset);
		config.SetValue("colors", "thick", _thickColor);
		config.SetValue("colors", "thin", _thinColor);
		config.SetValue("materials", "thick", _thickMaterial);
		config.SetValue("materials", "thin", _thinMaterial);
		config.SetValue("rules", "show", _showRules);
		config.SetValue("wood", "show", _showWood);
		config.SetValue("wood", "grain_along", _grain == Grain.Sides ? "sides" : "long_diagonal");
		var fixes = new Godot.Collections.Array();
		foreach (List<TileEdit> fix in _fixes) {
			var edits = new Godot.Collections.Array();
			foreach (TileEdit edit in fix) {
				edits.Add(new Godot.Collections.Dictionary {
					{ "old", edit.OldCenters },
					{ "thin", edit.NewThin.Select(b => (byte)(b ? 1 : 0)).ToArray() },
					{ "new", edit.NewCorners.SelectMany(corners => corners).ToArray() },
				});
			}
			fixes.Add(edits);
		}
		config.SetValue("rules", "fixes", fixes);
	}

	// The plan as text, to tell whether two are the same.
	private string PlanText() {
		var config = new ConfigFile();
		WriteState(config);
		return config.EncodeToText();
	}

	// --- Saved layouts ----------------------------------------------------------------

	// Each saved layout is a file of its own in LayoutsDir: what WriteState writes, with
	// the layout's name, when it was saved, and the view - so loading it brings back
	// exactly what was on screen.

	private static string LayoutPath(string name) {
		var file = new StringBuilder();
		foreach (char c in name)
			file.Append(c < ' ' || "\\/:*?\"<>|%".Contains(c) ? '_' : c);
		string safe = file.ToString().Trim().TrimEnd('.');
		return $"{LayoutsDir}/{(safe == "" ? "layout" : safe)}.cfg";
	}

	// Fills the list with the saved layouts, newest first, selecting the one at
	// `select` - or else the one last saved or loaded.
	private void ListLayouts(string select = null) {
		var layouts = new List<(string Path, string Name, string SavedAt)>();
		if (DirAccess.DirExistsAbsolute(LayoutsDir)) {
			foreach (string file in DirAccess.GetFilesAt(LayoutsDir)) {
				string path = $"{LayoutsDir}/{file}";
				var config = new ConfigFile();
				if (!file.EndsWith(".cfg") || config.Load(path) != Error.Ok)
					continue;
				layouts.Add((path, (string)config.GetValue("layout", "name", file.GetBaseName()), (string)config.GetValue("layout", "saved_at", "")));
			}
		}
		layouts.Sort((a, b) => string.CompareOrdinal(b.SavedAt, a.SavedAt)); // ISO times sort as text
		select ??= _layoutName == "" ? null : LayoutPath(_layoutName);
		_layoutList.Clear();
		_layoutPaths.Clear();
		foreach ((string path, string name, string savedAt) in layouts) {
			string when = savedAt.Length >= 16 ? $"   {savedAt.Substring(0, 10)} {savedAt.Substring(11, 5)}" : "";
			_layoutList.AddItem(name + when);
			_layoutPaths.Add(path);
		}
		if (layouts.Count == 0)
			_layoutList.AddItem("No saved layouts yet");
		_layoutList.Disabled = _loadButton.Disabled = _deleteButton.Disabled = layouts.Count == 0;
		_layoutList.Selected = Math.Max(0, _layoutPaths.FindIndex(path => SamePath(path, select)));
	}

	// File names don't tell case apart on Windows.
	private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

	private void SaveLayout() {
		string name = _layoutNameField.Text.Trim();
		if (name == "") {
			_layoutStatus.Text = "Give the layout a name first.";
			return;
		}
		string path = LayoutPath(name);
		var existing = new ConfigFile();
		if (FileAccess.FileExists(path) && existing.Load(path) == Error.Ok)
			Confirm($"Replace the saved layout \"{(string)existing.GetValue("layout", "name", name)}\" with this one?", "Replace", () => WriteLayout(name, path));
		else
			WriteLayout(name, path);
	}

	private void WriteLayout(string name, string path) {
		var config = new ConfigFile();
		config.SetValue("layout", "name", name);
		config.SetValue("layout", "saved_at", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture));
		WriteState(config);
		config.SetValue("view", "position", _camera.Position);
		config.SetValue("view", "zoom", _camera.Zoom.X);
		DirAccess.MakeDirRecursiveAbsolute(LayoutsDir);
		Error error = config.Save(path);
		if (error != Error.Ok) {
			_layoutStatus.Text = $"Couldn't save the layout ({error}).";
			return;
		}
		_layoutName = name;
		ListLayouts(path);
		_layoutStatus.Text = $"Saved \"{name}\".";
	}

	private void LoadSelectedLayout() {
		if (!TrySelectedLayout(out string path, out ConfigFile config, out string name))
			return;
		if (IsUnsaved())
			Confirm($"Load \"{name}\"? The layout on show now isn't saved - it will be replaced.", "Load", () => ApplyLayout(config, name));
		else
			ApplyLayout(config, name);
	}

	private void ApplyLayout(ConfigFile config, string name) {
		ReadState(config);
		_layoutName = name;
		float zoom = Mathf.Clamp((float)config.GetValue("view", "zoom", _camera.Zoom.X), MinZoom, MaxZoom);
		_camera.Zoom = new Vector2(zoom, zoom);
		_camera.Position = (Vector2)config.GetValue("view", "position", _camera.Position);
		_dirty = true;
		// Every field shows the layout's values when the panel is made afresh.
		_panelLayer.QueueFree();
		BuildPanel();
		_layoutStatus.Text = $"Loaded \"{name}\".";
	}

	private void DeleteSelectedLayout() {
		if (!TrySelectedLayout(out string path, out _, out string name))
			return;
		Confirm($"Delete the saved layout \"{name}\"?", "Delete", () => {
			if (DirAccess.RemoveAbsolute(path) != Error.Ok) {
				_layoutStatus.Text = $"Couldn't delete \"{name}\".";
				return;
			}
			if (SamePath(path, LayoutPath(_layoutName)))
				_layoutName = "";
			ListLayouts();
			_layoutStatus.Text = $"Deleted \"{name}\".";
		});
	}

	private bool TrySelectedLayout(out string path, out ConfigFile config, out string name) {
		int index = _layoutList.Selected;
		path = index >= 0 && index < _layoutPaths.Count ? _layoutPaths[index] : null;
		config = new ConfigFile();
		name = null;
		if (path == null || config.Load(path) != Error.Ok) {
			_layoutStatus.Text = "Couldn't read that layout.";
			ListLayouts();
			return false;
		}
		name = (string)config.GetValue("layout", "name", path.GetFile().GetBaseName());
		return true;
	}

	// Whether the plan on show differs from the layout last saved or loaded - or there
	// isn't one, as when the planner's still on the plan it kept from last time.
	private bool IsUnsaved() {
		var saved = new ConfigFile();
		if (_layoutName == "" || saved.Load(LayoutPath(_layoutName)) != Error.Ok)
			return true;
		foreach (string section in new[] { "layout", "view" }) {
			if (saved.HasSection(section))
				saved.EraseSection(section);
		}
		return saved.EncodeToText() != PlanText();
	}

	private void Confirm(string question, string action, Action confirmed) {
		_confirm.DialogText = question;
		_confirm.OkButtonText = action;
		_confirmed = confirmed;
		_confirm.PopupCentered();
	}
}
