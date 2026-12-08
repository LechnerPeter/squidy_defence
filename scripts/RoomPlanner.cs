using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

// Room Planner - exported, an app of its own: Room Planner.exe (see Standalone); in
// the editor, the title screen reaches it too. Lays a real floor of one or two tile
// types - oak and walnut to start with, or any of ten woods (photos of real wood, in
// colors of your choosing) - into a room, in centimetres (1 world unit = 1 cm): a
// rectangle of a given size, or any outline of straight walls, drawn and edited with
// the mouse (see Room outline).
// The pattern - Penrose's rhombi, or his kites and darts, Ammann-Beenker's squares
// and rhombi, the "hat" einstein, or one of parquet's classic lays: herringbone,
// chevron, straight, basket weave, ladder or windmill (see FloorPatterns) - covers
// the room plus a margin of padding all round, and can be slid and turned under the
// room's walls to choose where it gets cut; every change updates what it takes:
// whole tiles, tiles that need cutting to fit along a wall - or short of it, by an
// expansion gap - and awkwardly small cut pieces. The planner can look for where to
// slide it for the fewest of those (see Finding a good position), and reckons the
// skirting boards, too.
//
// Unlike the game's boards, the Penrose rhombi are a true Penrose tiling (see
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
	private const string AppName = "Room Planner";
	private const float PanelWidth = 340.0f;

	// The "Room Planner" export preset (export_presets.cfg) builds the planner as an app
	// of its own: its build carries this feature tag, which makes the planner its main
	// scene (see project.godot) - so there's no title screen to go back to. The plans
	// stay where they've always been, in the game's user:// folder: Godot names that
	// folder after the project, and both builds keep the project's name.
	private const string StandaloneFeature = "room_planner";
	private static bool Standalone => OS.HasFeature(StandaloneFeature);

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

	// Drawing and editing the room's outline: how near (on screen) the pointer has to
	// be to grab a corner, or to close the outline on its first corner, and to line a
	// corner up with another's x or y. Walls within AngleSnap degrees of a multiple of
	// 45 are snapped to it.
	private const float GrabPixels = 10.0f;
	private const float AlignPixels = 8.0f;
	private const float AngleSnap = 5.0f;
	private const float MinRoomArea = 400.0f; // cm²

	// Real parquet stops short of the walls - by an expansion gap, hidden under the
	// skirting, that lets it swell and shrink with the seasons. Its tiles are cut to
	// the gap's line rather than to the walls.
	private const float MaxWallGap = 5.0f;

	// Skirting boards come in lengths, and a tenth more than the walls take is bought
	// for the cuts at corners and doorways - the usual allowance.
	private const float DefaultBoardLength = 240.0f;
	private const float SkirtingAllowance = 0.1f;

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
	private static readonly Color Draft = new Color(1.0f, 0.8f, 0.25f); // an outline being drawn, and the handles of one being edited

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

	// The floor patterns on offer (see FloorPatterns), each of one or two tile types:
	// type 0, oak to start with, and type 1, walnut.
	private enum Pattern {
		PenroseRhombs, // thick and thin - the one with matching rules to keep (see Hand fixes)
		KitesAndDarts,
		AmmannBeenker, // squares and 45-degree rhombi
		Hats,          // hats and mirrored hats
		Herringbone,   // planks one way and the other, singly or in twos or threes
		Chevron,       // parallelogram planks, A and B mirror images
		Straight,      // planks in rows, one type
		BasketWeave,   // squares of planks, one way and the other
		Ladder,        // rails and rungs
		Windmill,      // planks round square inserts
	}

	// How a straight lay's rows' joints are staggered (see FloorPatterns.Straight).
	private enum Stagger {
		Wild,    // each row on by a different amount
		Half,    // English bond
		Third,
		Quarter,
	}

	// Each Stagger's name in settings and the export, in the panel's list, and for
	// FloorPatterns.Straight: the joints are 1/that of a plank on from the row
	// before's (0: wild).
	private static readonly string[] StaggerKeys = { "wild", "half", "third", "quarter" };
	private static readonly string[] StaggerNames = { "Wild (at random)", "Half a plank", "A third of a plank", "A quarter of a plank" };
	private static readonly int[] StaggerParts = { 0, 2, 3, 4 };

	// The chevron's cuts on offer: the angle between a plank's long sides and its
	// ends - the chevrons' points are twice it.
	private static readonly float[] ChevronAngles = { 30.0f, 45.0f, 60.0f };

	private const int MaxCourses = 3;      // herringbone's planks side by side: triple
	private const int MinBasketPlanks = 2;
	private const int MaxBasketPlanks = 8;

	// What the planner calls a pattern and its two tile types.
	private sealed class PatternInfo {
		public string Key;       // in settings and the export
		public string Name;      // in the panel's list
		public string Described; // in the export: what the floor is
		public string[] Rows;    // each type's row in the tiles table, e.g. "Thick"
		public string[] Names;   // each type in full, e.g. "Thick rhombus"
		public string[] Words;   // each type in a sentence, e.g. "thick"
		public string[] Ids;     // each type in the export, e.g. "thick"
		public string[] Shapes;  // each type's shape, for the export
		public string RatioName; // e.g. "Thick : thin"
	}

	private static readonly Dictionary<Pattern, PatternInfo> Patterns = new Dictionary<Pattern, PatternInfo> {
		[Pattern.PenroseRhombs] = new PatternInfo {
			Key = "penrose_rhombs",
			Name = "Penrose rhombi",
			Described = "a true Penrose rhombus tiling (P3) of thick and thin rhombi, every tile edge to edge",
			Rows = new[] { "Thick", "Thin" },
			Names = new[] { "Thick rhombus", "Thin rhombus" },
			Words = new[] { "thick", "thin" },
			Ids = new[] { "thick", "thin" },
			Shapes = new[] { "rhombus", "rhombus" },
			RatioName = "Thick : thin",
		},
		[Pattern.KitesAndDarts] = new PatternInfo {
			Key = "kites_darts",
			Name = "Penrose kites and darts",
			Described = "a Penrose kite and dart tiling (P2), every tile edge to edge",
			Rows = new[] { "Kite", "Dart" },
			Names = new[] { "Kite", "Dart" },
			Words = new[] { "kites", "darts" },
			Ids = new[] { "kite", "dart" },
			Shapes = new[] { "kite", "dart (an arrowhead: a quadrilateral with one inward corner)" },
			RatioName = "Kite : dart",
		},
		[Pattern.AmmannBeenker] = new PatternInfo {
			Key = "ammann_beenker",
			Name = "Ammann-Beenker",
			Described = "an Ammann-Beenker tiling of squares and 45-degree rhombi, all sides equal, eightfold and never repeating, every tile edge to edge",
			Rows = new[] { "Square", "Rhombus" },
			Names = new[] { "Square", "Rhombus (45°)" },
			Words = new[] { "squares", "rhombi" },
			Ids = new[] { "square", "rhombus" },
			Shapes = new[] { "square", "rhombus" },
			RatioName = "Square : rhombus",
		},
		[Pattern.Hats] = new PatternInfo {
			Key = "hats",
			Name = "Einstein hats",
			Described = "the \"hat\" aperiodic monotile (Smith, Myers, Kaplan and Goodman-Strauss, 2023): one 13-sided tile and its mirror image, never repeating",
			Rows = new[] { "Hat", "Mirrored" },
			Names = new[] { "Hat", "Mirrored hat" },
			Words = new[] { "hats", "mirrored hats" },
			Ids = new[] { "hat", "mirrored_hat" },
			Shapes = new[] { "hat (13 sides)", "hat (13 sides), mirror image" },
			RatioName = "Hat : mirrored",
		},
		[Pattern.Herringbone] = new PatternInfo {
			Key = "herringbone",
			Name = "Herringbone",
			Described = "classic herringbone: rectangular planks, each at right angles to the ones it meets end on, zig-zagging along the pattern's x axis",
			Rows = new[] { "Plank A", "Plank B" },
			Names = new[] { "Plank A", "Plank B" },
			Words = new[] { "A planks", "B planks" },
			Ids = new[] { "plank_a", "plank_b" },
			Shapes = new[] { "rectangle", "rectangle" },
			RatioName = "A : B planks",
		},
		[Pattern.Chevron] = new PatternInfo {
			Key = "chevron",
			Name = "Chevron",
			Described = "chevron, or French herringbone: parallelogram planks with their ends cut at an angle, in bands along the pattern's x axis, leaning one way in one band and the other way in the next, so that their ends meet in a zig-zag of points",
			Rows = new[] { "Plank A", "Plank B" },
			Names = new[] { "Plank A", "Plank B" },
			Words = new[] { "A planks", "B planks" },
			Ids = new[] { "plank_a", "plank_b" },
			Shapes = new[] { "parallelogram", "parallelogram, the mirror image of plank A" },
			RatioName = "A : B planks",
		},
		[Pattern.Straight] = new PatternInfo {
			Key = "straight",
			Name = "Straight planks",
			Described = "a straight lay: planks end to end in rows along the pattern's x axis, each row's joints staggered from the last's",
			Rows = new[] { "Plank" },
			Names = new[] { "Plank" },
			Words = new[] { "planks" },
			Ids = new[] { "plank" },
			Shapes = new[] { "rectangle" },
			RatioName = "",
		},
		[Pattern.BasketWeave] = new PatternInfo {
			Key = "basket_weave",
			Name = "Basket weave",
			Described = "basket weave: squares of planks side by side, running along the pattern's x axis in one square and across it in the next, like a chessboard",
			Rows = new[] { "Plank A", "Plank B" },
			Names = new[] { "Plank A", "Plank B" },
			Words = new[] { "A planks", "B planks" },
			Ids = new[] { "plank_a", "plank_b" },
			Shapes = new[] { "rectangle", "rectangle" },
			RatioName = "A : B planks",
		},
		[Pattern.Ladder] = new PatternInfo {
			Key = "ladder",
			Name = "Ladder",
			Described = "a ladder lay: rows of planks end to end along the pattern's x axis (the rails), between rows of planks side by side across them (the rungs)",
			Rows = new[] { "Rail", "Rung" },
			Names = new[] { "Rail plank", "Rung plank" },
			Words = new[] { "rails", "rungs" },
			Ids = new[] { "rail", "rung" },
			Shapes = new[] { "rectangle", "rectangle" },
			RatioName = "Rails : rungs",
		},
		[Pattern.Windmill] = new PatternInfo {
			Key = "windmill",
			Name = "Windmill",
			Described = "a windmill lay: four planks round each square insert, turning like a windmill's sails, the squares they make laid in a grid",
			Rows = new[] { "Plank", "Insert" },
			Names = new[] { "Plank", "Square insert" },
			Words = new[] { "planks", "inserts" },
			Ids = new[] { "plank", "insert" },
			Shapes = new[] { "rectangle", "square" },
			RatioName = "Planks : inserts",
		},
	};

	private enum RoomShape {
		Rectangle, // _roomWidth by _roomDepth
		Drawn,     // _drawnCorners
	}

	// What the mouse does to the room's outline, if anything (see Room outline).
	private enum RoomTool {
		None,
		Draw, // clicks out a new outline, corner by corner
		Edit, // drags the outline's corners, adds and takes them away
	}

	// One tile as laid on the floor, in world space.
	private sealed class FloorTile {
		public int BoardId;                                         // its tile in _board
		public int Type;                                            // 0 or 1 (see Pattern)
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

	// A wood on offer: a photo of real veneer (see res://textures/wood/CREDITS.txt),
	// and the wood's own color, finished - which a tile type takes on when it's made of
	// the wood, to shade as it likes after.
	private sealed class Species {
		public string Key;     // in settings and the export
		public string Name;    // in the panel's lists - and, once chosen, the tile type's material
		public string Path;    // the photo
		public float SizeCm;   // the width of wood the photo shows - they're square
		public bool GrainDown; // the grain runs down the photo, else across it
		public Color Color;
	}

	private static readonly Species[] Woods = {
		new Species { Key = "ash", Name = "Ash", Path = "res://textures/wood/ash.jpg", SizeCm = 100.0f, Color = new Color(0.8f, 0.7f, 0.54f) },
		new Species { Key = "bamboo", Name = "Bamboo", Path = "res://textures/wood/bamboo.jpg", SizeCm = 100.0f, Color = new Color(0.85f, 0.71f, 0.48f) },
		new Species { Key = "cherry", Name = "Cherry", Path = "res://textures/wood/cherry.jpg", SizeCm = 100.0f, Color = new Color(0.72f, 0.45f, 0.3f) },
		new Species { Key = "maple", Name = "Maple", Path = "res://textures/wood/maple.jpg", SizeCm = 100.0f, Color = new Color(0.89f, 0.8f, 0.64f) },
		new Species { Key = "oak", Name = "Oak", Path = "res://textures/wood/oak.jpg", SizeCm = 183.0f, GrainDown = true, Color = Oak },
		new Species { Key = "olive", Name = "Olive", Path = "res://textures/wood/olive.jpg", SizeCm = 100.0f, Color = new Color(0.83f, 0.7f, 0.52f) },
		new Species { Key = "rosewood", Name = "Rosewood", Path = "res://textures/wood/rosewood.jpg", SizeCm = 100.0f, Color = new Color(0.45f, 0.25f, 0.16f) },
		new Species { Key = "sapele", Name = "Sapele", Path = "res://textures/wood/sapele.jpg", SizeCm = 100.0f, Color = new Color(0.58f, 0.34f, 0.22f) },
		new Species { Key = "teak", Name = "Teak", Path = "res://textures/wood/teak.jpg", SizeCm = 100.0f, Color = new Color(0.66f, 0.47f, 0.29f) },
		new Species { Key = "walnut", Name = "Walnut", Path = "res://textures/wood/walnut.jpg", SizeCm = 100.0f, Color = Walnut },
	};

	// Each tile type's wood to start with - and in plans from before there was a
	// choice.
	private static readonly string[] StartingWoods = { "oak", "walnut" };

	// The wood of that key - or the type's starting wood, if there's none.
	private static Species WoodNamed(string key, int type) =>
		Woods.FirstOrDefault(species => species.Key == key) ?? Woods.First(species => species.Key == StartingWoods[type]);

	// A wood's photo, loaded (see LoadPhoto).
	private sealed class Photo {
		public int Width, Height; // in pixels
		public byte[] Pixels;     // 3 bytes a pixel (red, green, blue), then its mipmaps
		public long[][] Counts;   // for each channel, how many of the photo's pixels have each value
	}

	// A tile type's wood as drawn: its species' photo, shaded to the type's color.
	private sealed class Wood {
		public Species Species;
		public byte[] Shaded;       // Tinted's work space, kept rather than made anew for every color
		public ImageTexture Texture;
		public Photo TexturePhoto;  // the photo Texture was made from,
		public Color TextureColor;  // and the color it was made in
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
	private Pattern _pattern = Pattern.PenroseRhombs;
	private float _edge = 20.0f;       // the Penrose rhombi's sides
	private float _kiteSide = 25.0f;   // kites' and darts' long sides
	private float _squareEdge = 20.0f; // Ammann-Beenker's sides
	private float _hatSide = 6.0f;     // a hat's short sides
	private float _plankWidth = 10.0f;  // herringbone's, chevron's, the straight lay's, the ladder's and the windmill's planks
	private float _plankLength = 60.0f;
	private int _herringboneCourses = 1; // planks side by side: 2 is double herringbone
	private float _chevronAngle = 45.0f; // between a chevron plank's long sides and its ends
	private Stagger _stagger = Stagger.Wild;
	private float _basketWidth = 10.0f;  // basket weave's planks: as long as this times _basketPlanks
	private int _basketPlanks = 6;
	private RoomShape _roomShape = RoomShape.Rectangle;
	private float _roomWidth = 555.0f;
	private float _roomDepth = 300.0f;
	private Vector2[] _drawnCorners = Array.Empty<Vector2>(); // kept while the room's a rectangle, too, for switching back
	private Vector2 _drawnAnchor; // see Anchor
	private float _padding = 20.0f;
	private float _wallGap;                          // the expansion gap: how far short of the walls the floor stops
	private float _doorways;                         // the skirting's: the door openings' widths, added up,
	private float _boardLength = DefaultBoardLength; // and how long its boards come
	private float _rotationDegrees;
	// Where in the endless pattern the room's Anchor sits - PenroseGenerator's
	// cutoutCenter. Sliding the pattern moves this.
	private Vector2 _patternOffset;
	private readonly Color[] _colors = { Oak, Walnut };         // each tile type's
	private readonly string[] _materials = { "Oak", "Walnut" }; // what each tile type is made of - for the export's shopping data
	private bool _showRules = true;
	private bool _showWood = true;
	private Grain _grain = Grain.Sides;
	private readonly List<List<TileEdit>> _fixes = new List<List<TileEdit>>(); // oldest first, one list per action (so Undo takes back a whole button press)

	private readonly Wood[] _woods = { new Wood { Species = WoodNamed(StartingWoods[0], 0) }, new Wood { Species = WoodNamed(StartingWoods[1], 1) } };

	// Each wood's photo once it's been wanted - null if it couldn't be loaded.
	private readonly Dictionary<Species, Photo> _photos = new Dictionary<Species, Photo>();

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

	// The room as last laid out (see UpdateRoomGeometry): its outline, the outline the
	// floor is laid to - the room's, pulled in by the expansion gap - and the room's
	// grown by the padding; their bounds and areas.
	private Vector2[] _roomOutline = Array.Empty<Vector2>();
	private Vector2[] _layOutline = Array.Empty<Vector2>();
	private Vector2[] _paddedOutline = Array.Empty<Vector2>();
	private Rect2 _roomBounds, _layBounds, _paddedBounds;
	private float _roomArea, _layArea, _paddedArea;

	// Finding a good position (see Finding a good position): the search under way, if
	// any; where the last search that moved the pattern moved it from, for Put back;
	// and a word on how it went.
	private PositionSearch _search;
	private Vector2? _searchedFrom;
	private string _searchMessage = SearchHint;

	// Drawing and editing the outline (see Room outline).
	private RoomTool _roomTool = RoomTool.None;
	private readonly List<Vector2> _draft = new List<Vector2>(); // the corners clicked so far while drawing
	private string _typedLength = "";                             // a wall's length being typed while drawing
	private Vector2 _draftPoint;                                  // where the next corner would go
	private int _grabbed = -1;                                    // the corner being dragged
	private int _hoveredHandle = -1;                              // a corner (0 to n - 1), or a wall's middle (n to 2n - 1)

	private Camera2D _camera;
	private MouseButton _pressedButton = MouseButton.None;
	private Vector2 _pressPosition;
	private bool _pressMoved;

	private CanvasLayer _panelLayer;
	private ScrollContainer _scroll;
	private Label _toolHint;
	private LineEdit _layoutNameField;
	private OptionButton _layoutList;
	private readonly List<string> _layoutPaths = new List<string>(); // the file behind each of _layoutList's items
	private Button _loadButton;
	private Button _deleteButton;
	private Label _layoutStatus;
	private ConfirmationDialog _confirm;
	private Action _confirmed; // what _confirm's OK does
	private Label _shapeInfo;
	private Button _searchButton;
	private Button _putBackButton;
	private Label _searchInfo;
	private readonly ColorPickerButton[] _colorPickers = new ColorPickerButton[2];
	private readonly LineEdit[] _materialFields = new LineEdit[2];
	private Label _woodNote;
	private Label _skirtingInfo;
	private readonly ColorRect[] _swatches = new ColorRect[2];
	private Button _drawButton;
	private Button _editButton;
	private GridContainer _cornerGrid;
	private Label _roomInfo;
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
		// The window starts out with the project's name - the game's.
		if (Standalone)
			GetWindow().Title = AppName;
		LoadSettings();
		// The wood photos are drawn mipmapped, so they don't shimmer zoomed out, and
		// repeat past their edges - they tile seamlessly. Each is loaded when it's
		// first wanted (see PhotoOf).
		TextureFilter = TextureFilterEnum.LinearWithMipmaps;
		TextureRepeat = TextureRepeatEnum.Enabled;
		_camera = new Camera2D();
		AddChild(_camera);
		_camera.MakeCurrent();
		_confirm = new ConfirmationDialog { Title = AppName, DialogAutowrap = true, MinSize = new Vector2I(380, 0) };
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
		// A search for a good position is for the plan as it was when it started.
		if (_dirty && _search != null)
			StopSearch("Stopped: the plan changed while searching.");
		if (_dirty)
			Regenerate();
		if (_search != null)
			StepSearch();
		if (_showWood) {
			for (int type = 0; type < 2; type++)
				UpdateWood(_woods[type], _colors[type]);
		}
	}

	private PatternInfo Info => Patterns[_pattern];

	// The room's corners, in cm: a rectangle's clockwise (as seen on screen) from its
	// top-left corner, or the outline drawn.
	private Vector2[] RoomCorners => IsDrawn
		? _drawnCorners
		: new[] { Vector2.Zero, new Vector2(_roomWidth, 0.0f), new Vector2(_roomWidth, _roomDepth), new Vector2(0.0f, _roomDepth) };

	private bool IsDrawn => _roomShape == RoomShape.Drawn && _drawnCorners.Length >= 3;

	// The point of the room the pattern is laid from: where _patternOffset sits, and
	// what the pattern turns about. A rectangle's middle; for a drawn room, a point
	// fixed when it was drawn, so that moving its corners doesn't move the pattern.
	private Vector2 Anchor => IsDrawn ? _drawnAnchor : new Vector2(_roomWidth, _roomDepth) / 2.0f;

	// The pattern's own unit of length - its main tile size.
	private float PatternUnit => _pattern switch {
		Pattern.PenroseRhombs => _edge,
		Pattern.KitesAndDarts => _kiteSide,
		Pattern.AmmannBeenker => _squareEdge,
		Pattern.Hats => _hatSide,
		Pattern.BasketWeave => _basketWidth,
		_ => PlankWidth, // the plank patterns
	};

	// How many tile types the pattern has: 1 or 2.
	private int TypeCount => Info.Rows.Length;

	// A plank's sides, whichever way round they were typed in.
	private float PlankWidth => Mathf.Min(_plankWidth, _plankLength);
	private float PlankLength => Mathf.Max(_plankWidth, _plankLength);

	// A basket weave plank's length: its square's side.
	private float BasketLength => _basketWidth * _basketPlanks;

	// A chevron plank's end, cut across it at _chevronAngle to its long sides.
	private float ChevronEnd => PlankWidth / Mathf.Sin(Mathf.DegToRad(_chevronAngle));

	// A windmill's square insert's sides: as long as its planks less their width.
	private float InsertSide => PlankLength - PlankWidth;

	private Vector2 ToWorld(Vector2 boardPoint) => boardPoint.Rotated(Mathf.DegToRad(_rotationDegrees)) + Anchor;
	private Vector2 ToPattern(Vector2 boardPoint) => (boardPoint + _patternOffset) / PatternUnit;
	private Vector2 FromPattern(Vector2 patternPoint) => patternPoint * PatternUnit - _patternOffset;

	private void UpdateRoomGeometry() {
		_roomOutline = RoomCorners;
		_roomArea = Mathf.Abs(PolygonMath.SignedArea(_roomOutline));
		_roomBounds = BoundsOf(_roomOutline);
		_layOutline = Shrunk(_roomOutline, _wallGap);
		_layArea = Mathf.Abs(PolygonMath.SignedArea(_layOutline));
		_layBounds = BoundsOf(_layOutline);
		_paddedOutline = Grown(_roomOutline, _padding);
		_paddedArea = Mathf.Abs(PolygonMath.SignedArea(_paddedOutline));
		_paddedBounds = BoundsOf(_paddedOutline);
	}

	// The outline pushed out by `distance` all round - whichever way round it's wound.
	private static Vector2[] Grown(Vector2[] outline, float distance) {
		Vector2[] best = outline;
		float bestArea = Mathf.Abs(PolygonMath.SignedArea(outline));
		if (distance <= 0.0f)
			return best;
		foreach (Vector2[] wound in new[] { outline, outline.Reverse().ToArray() }) {
			foreach (Vector2[] grown in Geometry2D.OffsetPolygon(wound, distance, Geometry2D.PolyJoinType.Miter)) {
				float area = Mathf.Abs(PolygonMath.SignedArea(grown));
				if (area > bestArea) {
					best = grown;
					bestArea = area;
				}
			}
		}
		return best;
	}

	// The outline pulled in by `distance` all round, whichever way round it's wound,
	// its corners kept sharp - the biggest piece of it, where a passage narrower than
	// twice the distance splits it; the outline itself, if nothing's left of it.
	private static Vector2[] Shrunk(Vector2[] outline, float distance) {
		if (distance <= 0.0f)
			return outline;
		float area = Mathf.Abs(PolygonMath.SignedArea(outline));
		Vector2[] best = null;
		float bestArea = 0.0f;
		foreach (Vector2[] wound in new[] { outline, outline.Reverse().ToArray() }) {
			foreach (Vector2[] shrunk in Geometry2D.OffsetPolygon(wound, -distance, Geometry2D.PolyJoinType.Miter)) {
				float shrunkArea = Mathf.Abs(PolygonMath.SignedArea(shrunk));
				if (shrunkArea < area && shrunkArea > bestArea) {
					best = shrunk;
					bestArea = shrunkArea;
				}
			}
		}
		return best ?? outline;
	}

	private static Vector2 Average(Vector2[] points) {
		Vector2 sum = Vector2.Zero;
		foreach (Vector2 p in points)
			sum += p;
		return sum / points.Length;
	}

	// --- The pattern ----------------------------------------------------------------

	// Rebuilds everything from the settings.
	private void Regenerate() {
		_dirty = false;
		UpdateRoomGeometry();
		GenerateBoard();
		Refresh();
	}

	// The stretch of pattern under the padded room, where _patternOffset puts it - for
	// the Penrose rhombi a few tiles more all round, so circles at the edge stay whole,
	// oriented to the matching rules, with the hand fixes applied again on top. `beyond`
	// reaches that much further out.
	private void GenerateBoard(float beyond = 0.0f) {
		_board = new List<BoardTile>();
		_vertices = new List<BoardVertex>();
		_tooManyTiles = _paddedArea / MeanTileArea > MaxTiles;
		if (!_tooManyTiles) {
			bool rhombs = _pattern == Pattern.PenroseRhombs;
			Rect2 keep = _paddedBounds.Grow((rhombs ? 3.0f * _edge : TileReach) + beyond);
			// The generators keep tiles whose middles are within `radius` of the
			// anchor, so reach the corners of `keep`; only those inside it are kept.
			Vector2 anchor = Anchor;
			float radius = new[] { keep.Position, keep.End, new Vector2(keep.Position.X, keep.End.Y), new Vector2(keep.End.X, keep.Position.Y) }.Max(corner => corner.DistanceTo(anchor));
			if (rhombs) {
				var near = new List<PenroseTileInstance>();
				foreach (PenroseTileInstance raw in PenroseGenerator.Generate(_edge, radius, _patternOffset, PenroseGenerator.GenuineGamma)) {
					if (keep.HasPoint(ToWorld(Average(raw.Corners))))
						near.Add(raw);
				}
				(_board, _vertices) = PenroseTiling.Orient(near, _edge, repair: false);
				if (ApplyFixes())
					_vertices = PenroseTiling.BuildAdjacency(_board);
			}
			else {
				// The other patterns have no rules to keep: their tiles go straight on
				// the board, type 1 marked as IsThin.
				foreach (FloorPatterns.Tile tile in GeneratePattern(radius)) {
					Vector2 middle = Average(tile.Corners);
					if (keep.HasPoint(ToWorld(middle)))
						_board.Add(new BoardTile { Id = _board.Count, IsThin = tile.Type == 1, Corners = tile.Corners, Center = middle });
				}
			}
		}
	}

	private List<FloorPatterns.Tile> GeneratePattern(float radius) => _pattern switch {
		Pattern.KitesAndDarts => FloorPatterns.KitesAndDarts(_kiteSide, _patternOffset, radius),
		Pattern.AmmannBeenker => FloorPatterns.AmmannBeenker(_squareEdge, _patternOffset, radius),
		Pattern.Hats => FloorPatterns.Hats(_hatSide, _patternOffset, radius),
		Pattern.Herringbone => FloorPatterns.Herringbone(PlankWidth, PlankLength, _herringboneCourses, _patternOffset, radius),
		Pattern.Chevron => FloorPatterns.Chevron(PlankWidth, PlankLength, _chevronAngle, _patternOffset, radius),
		Pattern.Straight => FloorPatterns.Straight(PlankWidth, PlankLength, StaggerParts[(int)_stagger], _patternOffset, radius),
		Pattern.BasketWeave => FloorPatterns.BasketWeave(_basketWidth, _basketPlanks, _patternOffset, radius),
		Pattern.Ladder => FloorPatterns.Ladder(PlankWidth, PlankLength, _patternOffset, radius),
		Pattern.Windmill => FloorPatterns.Windmill(PlankWidth, PlankLength, _patternOffset, radius),
		_ => throw new InvalidOperationException("The Penrose rhombi come from PenroseGenerator."),
	};

	private static readonly float Phi = (1.0f + Mathf.Sqrt(5.0f)) / 2.0f;

	// A hat's area over its short side squared: the 8 kites of the grid it's drawn on.
	private const float HatArea = 13.856406f;

	// One tile's area, in cm².
	private float TypeArea(int type) => _pattern switch {
		Pattern.KitesAndDarts => type == 0
			? _kiteSide * _kiteSide * Mathf.Sin(Mathf.DegToRad(36.0f))
			: Mathf.Pow(_kiteSide / Phi, 2.0f) * Mathf.Sin(Mathf.DegToRad(108.0f)),
		Pattern.AmmannBeenker => _squareEdge * _squareEdge * (type == 0 ? 1.0f : Mathf.Sin(Mathf.DegToRad(45.0f))),
		Pattern.Hats => HatArea * _hatSide * _hatSide,
		Pattern.BasketWeave => _basketWidth * BasketLength,
		Pattern.Windmill when type == 1 => InsertSide * InsertSide,
		Pattern.PenroseRhombs => _edge * _edge * Mathf.Sin(Mathf.DegToRad(type == 0 ? 72.0f : 36.0f)),
		_ => PlankWidth * PlankLength, // a plank - the chevron's a parallelogram, its long side times its width
	};

	// How many tiles of type 0 there are to each of type 1 across a large floor (for
	// patterns of two types).
	private float LongRunRatio => _pattern switch {
		Pattern.AmmannBeenker => 1.0f / Mathf.Sqrt(2.0f),
		Pattern.Hats => Mathf.Pow(Phi, 4.0f),
		Pattern.Ladder => PlankWidth / PlankLength, // a rail's length of rail takes a rung per plank width
		Pattern.Windmill => 4.0f,
		Pattern.PenroseRhombs or Pattern.KitesAndDarts => Phi,
		_ => 1.0f, // herringbone, chevron, basket weave: as many one way as the other
	};

	// A windmill of square planks has no inserts.
	private bool HasNoInserts => _pattern == Pattern.Windmill && InsertSide < 0.01f;

	private float MeanTileArea => TypeCount == 1 || HasNoInserts
		? TypeArea(0)
		: (LongRunRatio * TypeArea(0) + TypeArea(1)) / (LongRunRatio + 1.0f);

	// How far a tile reaches from its middle, at most - the margin of pattern laid
	// round the padding so that none of its tiles is missed.
	private float TileReach => _pattern switch {
		Pattern.KitesAndDarts => _kiteSide,
		Pattern.AmmannBeenker => _squareEdge,
		Pattern.Hats => 4.0f * _hatSide,
		Pattern.Chevron => PlankLength / 2.0f + ChevronEnd,
		Pattern.BasketWeave => BasketLength / 2.0f + _basketWidth,
		Pattern.PenroseRhombs => _edge,
		_ => PlankLength / 2.0f + PlankWidth, // the other plank patterns
	};

	// After anything changes the pattern or how it lies: which tiles break the rules,
	// and the floor laid from it.
	private void Refresh() {
		_ruleBreakers = FindRuleBreakers();
		BuildFloor();
		LayWood();
		UpdateCounts();
		UpdateRuleInfo();
		UpdateHover();
		QueueRedraw();
	}

	// The _board ids of the tiles that break the matching rules - which only the
	// Penrose rhombi have.
	private HashSet<int> FindRuleBreakers() {
		if (_pattern != Pattern.PenroseRhombs)
			return new HashSet<int>();
		var instances = new List<PenroseTileInstance>(_board.Count);
		foreach (BoardTile tile in _board)
			instances.Add(new PenroseTileInstance { Kind = tile.IsThin ? TileKind.Thin : TileKind.Thick, Corners = tile.Corners });
		return PenroseTileRules.FindProblemTiles(instances, _edge);
	}

	// Lays the pattern into the room, sorting each tile by where it lands: the floor
	// reaches the expansion gap's line, short of the walls, and the tiles are cut to it.
	// The board can be laid `shifted` back by that much (see ScoreAt).
	private void BuildFloor(Vector2 shifted = default) {
		_floor.Clear();
		_hovered = -1;
		foreach (BoardTile boardTile in _board) {
			var corners = new Vector2[boardTile.Corners.Length];
			for (int i = 0; i < corners.Length; i++)
				corners[i] = ToWorld(boardTile.Corners[i] - shifted);
			Rect2 bounds = BoundsOf(corners);
			if (!bounds.Intersects(_paddedBounds) || !Overlaps(corners, _paddedOutline))
				continue;
			var tile = new FloorTile {
				BoardId = boardTile.Id,
				Type = boardTile.IsThin ? 1 : 0,
				Corners = corners,
				Area = PieceArea(corners), // as precise as its pieces' areas, to tell what's missing from it
				PatternCenter = ToPattern(Average(boardTile.Corners) - shifted),
			};
			if (LiesInside(corners, bounds)) {
				tile.Placement = Placement.Whole;
				tile.InsideArea = tile.Area;
			}
			else {
				// The tile's pieces inside the room - but not slivers: rounding artifacts
				// of a corner or side touching a wall, not pieces anyone would cut.
				var parts = new List<Vector2[]>();
				float inside = 0.0f;
				if (bounds.Intersects(_layBounds)) {
					foreach (Vector2[] part in Geometry2D.IntersectPolygons(corners, _layOutline)) {
						float area = PieceArea(part);
						if (area < Sliver)
							continue;
						parts.Add(part);
						inside += area;
					}
				}
				// Missing this little, a tile is one lying right along the walls.
				if (inside < Sliver) {
					tile.Placement = Placement.Outside;
				}
				else if (inside > tile.Area - Sliver) {
					tile.Placement = Placement.Whole;
					tile.InsideArea = tile.Area;
				}
				else {
					tile.Placement = Placement.Cut;
					tile.InsideParts = parts.ToArray();
					tile.InsideArea = inside;
				}
			}
			_floor.Add(tile);
		}
	}

	private const float Sliver = 0.01f; // cm²: less of a tile than this, in the room or out of it, is rounding

	// A cut piece's area, worked out from its own first corner rather than the origin -
	// far from the origin a thin piece's area gets lost in the rounding.
	private static float PieceArea(Vector2[] piece) {
		float twice = 0.0f;
		for (int i = 1; i + 1 < piece.Length; i++)
			twice += (piece[i] - piece[0]).Cross(piece[i + 1] - piece[0]);
		return Mathf.Abs(twice) / 2.0f;
	}

	// Whether two polygons have any area in common.
	private static bool Overlaps(Vector2[] corners, Vector2[] outline) =>
		corners.Any(corner => PolygonMath.Contains(outline, corner)) || Geometry2D.IntersectPolygons(corners, outline).Count > 0;

	// Whether a tile lies wholly inside the floor - touching its edge counts - without
	// the cost of cutting it out: every corner of it inside, no corner of the floor
	// poking into it and no edge of it passing through it.
	private bool LiesInside(Vector2[] corners, Rect2 bounds) {
		const float Slack = 0.01f;
		if (!_layBounds.Grow(Slack).Encloses(bounds))
			return false;
		foreach (Vector2 corner in corners) {
			if (!PolygonMath.Contains(_layOutline, corner) && PolygonMath.DistanceToEdges(_layOutline, corner) > Slack)
				return false;
		}
		Rect2 within = bounds.Grow(-Slack);
		for (int i = 0; i < _layOutline.Length; i++) {
			Vector2 a = _layOutline[i], b = _layOutline[(i + 1) % _layOutline.Length];
			if (within.HasPoint(a) && PolygonMath.Contains(corners, a) && PolygonMath.DistanceToEdges(corners, a) > Slack)
				return false;
			if (!within.Intersects(BoundsOf(new[] { a, b })))
				continue;
			for (int j = 0; j < corners.Length; j++) {
				if (CrossesThrough(a, b, corners[j], corners[(j + 1) % corners.Length], Slack))
					return false;
			}
		}
		return true;
	}

	// Whether segments ab and cd cross, each passing from one side of the other to the
	// other - by more than `slack` - rather than just touching.
	private static bool CrossesThrough(Vector2 a, Vector2 b, Vector2 c, Vector2 d, float slack) {
		float abLength = a.DistanceTo(b), cdLength = c.DistanceTo(d);
		if (abLength < slack || cdLength < slack)
			return false;
		float c1 = (b - a).Cross(c - a) / abLength, d1 = (b - a).Cross(d - a) / abLength;
		float a2 = (d - c).Cross(a - c) / cdLength, b2 = (d - c).Cross(b - c) / cdLength;
		return ((c1 > slack && d1 < -slack) || (c1 < -slack && d1 > slack)) && ((a2 > slack && b2 < -slack) || (a2 < -slack && b2 > slack));
	}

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
			Species wood = _woods[tile.Type].Species;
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

	// The way the grain runs on a tile with these corners, as a unit vector: along its
	// longest side - and where it has several that aren't parallel (a rhombus's four,
	// a kite's two long ones), the one that leaves its sharpest corner on the same
	// hand every time, as when all the tiles are cut from planks alike; on a square,
	// whichever is nearest the pattern's own x axis - or along its long diagonal,
	// joining its two corners furthest apart.
	private Vector2 GrainDirection(Vector2[] corners) {
		int n = corners.Length;
		if (_grain == Grain.LongDiagonal) {
			Vector2 farthest = corners[1] - corners[0];
			for (int i = 0; i < n; i++) {
				for (int j = i + 1; j < n; j++) {
					if ((corners[j] - corners[i]).Length() > farthest.Length() + 0.001f)
						farthest = corners[j] - corners[i];
				}
			}
			return farthest.Normalized();
		}
		var sides = new Vector2[n];
		float longest = 0.0f;
		for (int i = 0; i < n; i++) {
			sides[i] = corners[(i + 1) % n] - corners[i];
			longest = Mathf.Max(longest, sides[i].Length());
		}
		bool IsLongest(int side) => sides[(side + n) % n].Length() > longest * 0.999f;
		Vector2 first = sides[Enumerable.Range(0, n).First(IsLongest)];
		if (Enumerable.Range(0, n).Where(IsLongest).All(i => Mathf.Abs(sides[i].Normalized().Cross(first.Normalized())) < 0.001f))
			return first.Normalized();

		// The sharpest corner between two longest sides - the first, where it has two
		// alike (a rhombus) - and the side leaving it on the same hand every time.
		int sharp = -1, between = 0;
		float sharpest = float.PositiveInfinity;
		bool alike = true;
		for (int i = 0; i < n; i++) {
			if (!IsLongest(i - 1) || !IsLongest(i))
				continue;
			between++;
			float angle = Mathf.Pi - sides[(i + n - 1) % n].AngleTo(sides[i]);
			if (sharp >= 0 && Mathf.Abs(angle - sharpest) > 0.001f)
				alike = false;
			if (angle < sharpest - 0.001f) {
				sharp = i;
				sharpest = angle;
			}
		}
		if (alike && between == n) {
			// Every corner alike: the side nearest the pattern's x axis (either way
			// along it), the one at 45 rather than 135 degrees on a square turned so.
			float axis = Mathf.DegToRad(_rotationDegrees);
			return sides.OrderBy(side => Mathf.PosMod(side.Angle() - axis + 0.0001f, Mathf.Pi)).First().Normalized();
		}
		Vector2 next = sides[sharp];
		Vector2 previous = -sides[(sharp + n - 1) % n];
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

	// A wood's photo, loaded the first time it's wanted; null if it can't be.
	private Photo PhotoOf(Species wood) {
		if (!_photos.TryGetValue(wood, out Photo photo))
			_photos[wood] = photo = LoadPhoto(wood.Path);
		return photo;
	}

	// Straight from the file, which is kept as it is rather than imported (see
	// res://textures/wood/CREDITS.txt) - the planner makes its own textures from it.
	private static Photo LoadPhoto(string path) {
		byte[] bytes = FileAccess.GetFileAsBytes(path);
		var image = new Image();
		if (bytes.Length == 0 || image.LoadJpgFromBuffer(bytes) != Error.Ok) {
			GD.PushWarning($"Room Planner: couldn't load the wood photo {path} - its tiles keep their plain color.");
			return null;
		}
		image.Convert(Image.Format.Rgb8);
		// The mipmaps are made once, here, and shaded along with the photo (see
		// Tinted) - near enough the same as making them from each shaded photo, and
		// quicker while a color is being dragged.
		image.GenerateMipmaps();
		var photo = new Photo {
			Width = image.GetWidth(),
			Height = image.GetHeight(),
			Pixels = image.GetData(),
			Counts = new[] { new long[256], new long[256], new long[256] },
		};
		for (int i = 0; i < 3 * photo.Width * photo.Height; i += 3) {
			photo.Counts[0][photo.Pixels[i]]++;
			photo.Counts[1][photo.Pixels[i + 1]]++;
			photo.Counts[2][photo.Pixels[i + 2]]++;
		}
		return photo;
	}

	// Remakes a tile type's wood texture if its wood or its color has changed since it
	// was made - or drops it, for a wood whose photo can't be loaded.
	private void UpdateWood(Wood wood, Color color) {
		Photo photo = PhotoOf(wood.Species);
		if (photo == wood.TexturePhoto && (photo == null || wood.TextureColor == color))
			return;
		if (photo == null) {
			wood.Texture = null;
		}
		else {
			if (wood.Shaded?.Length != photo.Pixels.Length)
				wood.Shaded = new byte[photo.Pixels.Length];
			Image image = Tinted(photo, color, wood.Shaded);
			// A texture only takes an image of its own size.
			if (wood.Texture == null || wood.TexturePhoto == null || wood.TexturePhoto.Width != photo.Width || wood.TexturePhoto.Height != photo.Height)
				wood.Texture = ImageTexture.CreateFromImage(image);
			else
				wood.Texture.Update(image);
		}
		wood.TexturePhoto = photo;
		wood.TextureColor = color;
		QueueRedraw();
	}

	// The photo in another color, made in `shaded` (as big as the photo's pixels):
	// each channel scaled up or down until its average is the color's, easing off
	// towards white rather than clipping - like the same wood stained darker or
	// bleached lighter, its grain kept.
	private static Image Tinted(Photo photo, Color color, byte[] shaded) {
		double total = (double)photo.Width * photo.Height;
		var levels = new byte[3][];
		for (int channel = 0; channel < 3; channel++) {
			long[] counts = photo.Counts[channel];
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
		byte[] pixels = photo.Pixels;
		byte[] red = levels[0], green = levels[1], blue = levels[2];
		for (int i = 0; i < pixels.Length; i += 3) {
			shaded[i] = red[pixels[i]];
			shaded[i + 1] = green[pixels[i + 1]];
			shaded[i + 2] = blue[pixels[i + 2]];
		}
		return Image.CreateFromData(photo.Width, photo.Height, true, Image.Format.Rgb8, shaded);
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
		DrawRect(_paddedBounds.Grow(20000.0f), Background);
		DrawColoredPolygon(_paddedOutline, PaddingBackground);

		// What's outside the room is drawn faded: the off-cuts of cut tiles, and the
		// padding's tiles, which only show how the pattern carries on past the walls.
		foreach (FloorTile tile in _floor) {
			if (tile.Placement == Placement.Whole) {
				DrawPiece(tile, tile.Corners, 1.0f);
				continue;
			}
			DrawPiece(tile, tile.Corners, 0.28f);
			foreach (Vector2[] part in tile.InsideParts) {
				// Drawn from the piece's own first corner: Godot triangulates in floats,
				// and far from the origin a thin piece would get lost in their rounding.
				var local = new Vector2[part.Length];
				for (int i = 0; i < part.Length; i++)
					local[i] = part[i] - part[0];
				DrawSetTransform(part[0]);
				DrawPiece(tile, local, 1.0f, part[0]);
				if (tile.IsSmallCut)
					DrawColoredPolygon(local, SmallCutTint);
				DrawSetTransform(Vector2.Zero);
			}
		}
		foreach (FloorTile tile in _floor)
			DrawClosed(tile.Corners, tile.Placement == Placement.Outside ? new Color(Joint, 0.4f) : Joint, -1.0f);

		if (ShowingRules) {
			foreach (FloorTile tile in _floor)
				DrawArcs(tile, pixel);
			foreach (FloorTile tile in _floor) {
				if (_ruleBreakers.Contains(tile.BoardId))
					DrawClosed(tile.Corners, RuleBreakerOutline, 3.0f * pixel);
			}
		}

		DrawClosed(_roomOutline, Wall, 3.0f * pixel);
		DrawDimensions(pixel);

		if (_hovered >= 0 && _roomTool == RoomTool.None)
			DrawClosed(_floor[_hovered].Corners, HoverOutline, 2.5f * pixel);
		DrawRoomTool(pixel);
	}

	// The matching rules only come with the Penrose rhombi.
	private bool ShowingRules => _showRules && _pattern == Pattern.PenroseRhombs;

	// Some or all of a tile - its wood, or with the wood hidden, its plain color - at
	// points relative to `origin`.
	private void DrawPiece(FloorTile tile, Vector2[] points, float alpha, Vector2 origin = default) {
		Texture2D wood = _showWood ? _woods[tile.Type].Texture : null;
		if (wood == null) {
			DrawColoredPolygon(points, new Color(_colors[tile.Type], alpha));
			return;
		}
		var uvs = new Vector2[points.Length];
		for (int i = 0; i < points.Length; i++)
			uvs[i] = tile.WoodUv * (points[i] + origin);
		DrawPolygon(points, new[] { new Color(tile.WoodShade, tile.WoodShade, tile.WoodShade, alpha) }, uvs, wood);
	}

	// The matching-rule arcs, as drawn on the game's boards (see Main.DrawMatchingRuleArcs).
	private void DrawArcs(FloorTile tile, float pixel) {
		var instance = new PenroseTileInstance { Kind = tile.Type == 1 ? TileKind.Thin : TileKind.Thick, Corners = tile.Corners };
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

	// The walls' lengths, sized to stay readable at any zoom: a rectangle's width
	// along its top wall and depth along its left one; a drawn room's every wall,
	// outside it along the wall.
	private void DrawDimensions(float pixel) {
		Font font = ThemeDB.FallbackFont;
		int size = Mathf.Max(1, Mathf.RoundToInt(14.0f * pixel));
		float gap = 10.0f * pixel;
		if (IsDrawn) {
			for (int i = 0; i < _roomOutline.Length; i++) {
				Vector2 a = _roomOutline[i], b = _roomOutline[(i + 1) % _roomOutline.Length];
				DrawAlongWall(a, b, $"{a.DistanceTo(b):0.#} cm", font, size, gap, Wall);
			}
			return;
		}
		var room = new Rect2(0.0f, 0.0f, _roomWidth, _roomDepth);
		DrawString(font, new Vector2(room.Position.X, room.Position.Y - gap), $"{_roomWidth:0.#} cm", HorizontalAlignment.Center, room.Size.X, size, Wall);
		DrawSetTransform(new Vector2(room.Position.X - gap, room.End.Y), -Mathf.Pi / 2.0f, Vector2.One);
		DrawString(font, Vector2.Zero, $"{_roomDepth:0.#} cm", HorizontalAlignment.Center, room.Size.Y, size, Wall);
		DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
	}

	// Text along the wall from a to b, on its outside, the right way up.
	private void DrawAlongWall(Vector2 a, Vector2 b, string text, Font font, int size, float gap, Color color) {
		Vector2 along = b - a;
		Vector2 middle = (a + b) / 2.0f;
		Vector2 outward = new Vector2(along.Y, -along.X).Normalized();
		if (PolygonMath.Contains(_roomOutline, middle + outward * 0.1f))
			outward = -outward;
		float angle = along.Angle();
		if (angle > Mathf.Pi / 2.0f + 0.001f)
			angle -= Mathf.Pi;
		else if (angle <= -Mathf.Pi / 2.0f + 0.001f)
			angle += Mathf.Pi;
		// Above the wall, as the text reads, if that's outside; else below it.
		float baseline = outward.Rotated(-angle).Y < 0.0f ? -gap : gap + font.GetAscent(size);
		float width = Mathf.Max(along.Length(), font.GetStringSize(text, HorizontalAlignment.Left, -1, size).X);
		DrawSetTransform(middle, angle, Vector2.One);
		DrawString(font, new Vector2(-width / 2.0f, baseline), text, HorizontalAlignment.Center, width, size, color);
		DrawSetTransform(Vector2.Zero, 0.0f, Vector2.One);
	}

	// The outline being drawn, or the handles of the one being edited.
	private void DrawRoomTool(float pixel) {
		if (_roomTool == RoomTool.Draw) {
			Font font = ThemeDB.FallbackFont;
			int size = Mathf.Max(1, Mathf.RoundToInt(14.0f * pixel));
			var points = new List<Vector2>(_draft) { _draftPoint };
			if (points.Count >= 2)
				DrawPolyline(points.ToArray(), Draft, 2.0f * pixel);
			foreach (Vector2 corner in _draft)
				DrawCircle(corner, 4.0f * pixel, Draft);
			if (_draft.Count >= 3)
				DrawArc(_draft[0], GrabPixels * pixel, 0.0f, Mathf.Tau, 24, IsClosing ? Draft : new Color(Draft, 0.45f), 2.0f * pixel);
			DrawCircle(_draftPoint, 3.0f * pixel, Wall);
			if (_draft.Count > 0) {
				string length = _typedLength != "" ? $"{_typedLength}_ cm" : $"{_draft[^1].DistanceTo(_draftPoint):0.#} cm";
				DrawString(font, _draftPoint + new Vector2(12.0f, -12.0f) * pixel, length, HorizontalAlignment.Left, -1, size, Draft);
			}
		}
		else if (_roomTool == RoomTool.Edit) {
			int n = _roomOutline.Length;
			for (int i = 0; i < n; i++) {
				Vector2 middle = (_roomOutline[i] + _roomOutline[(i + 1) % n]) / 2.0f;
				bool hot = _hoveredHandle == n + i;
				DrawCircle(middle, (hot ? 7.0f : 5.0f) * pixel, hot ? Draft : new Color(Draft, 0.55f));
				DrawLine(middle - new Vector2(3.0f, 0.0f) * pixel, middle + new Vector2(3.0f, 0.0f) * pixel, Background, 1.5f * pixel);
				DrawLine(middle - new Vector2(0.0f, 3.0f) * pixel, middle + new Vector2(0.0f, 3.0f) * pixel, Background, 1.5f * pixel);
			}
			for (int i = 0; i < n; i++) {
				bool hot = _hoveredHandle == i || _grabbed == i;
				float r = (hot ? 7.0f : 5.5f) * pixel;
				var square = new Rect2(_roomOutline[i] - new Vector2(r, r), new Vector2(2.0f * r, 2.0f * r));
				DrawRect(square, hot ? Draft : Wall);
				DrawRect(square, Background, false, 1.5f * pixel);
			}
		}
	}

	// --- Input ----------------------------------------------------------------------

	// Left drag slides the pattern, right or middle drag pans, the wheel zooms - and
	// with the rules showing, a left click turns a tile round and a right click
	// rotates a circle, as in the game's Penrose View. While the room's outline is
	// being drawn or edited, clicks work on that instead (see Room outline).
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
					// Typing goes to the floor again (a length while drawing, say).
					GetViewport().GuiReleaseFocus();
					_pressedButton = button.ButtonIndex;
					_pressPosition = button.Position;
					_pressMoved = false;
					if (_roomTool == RoomTool.Edit && button.ButtonIndex == MouseButton.Left)
						GrabHandle();
				}
				else if (button.ButtonIndex == _pressedButton) {
					if (_grabbed >= 0)
						DropCorner();
					else if (!_pressMoved)
						Click(button.ButtonIndex);
					_pressedButton = MouseButton.None;
				}
			}
		}
		else if (@event is InputEventMouseMotion motion) {
			// A release over the panel never arrives here, so check the button too.
			if (_pressedButton != MouseButton.None && !Input.IsMouseButtonPressed(_pressedButton)) {
				if (_grabbed >= 0)
					DropCorner();
				_pressedButton = MouseButton.None;
			}
			if (_pressedButton != MouseButton.None) {
				_pressMoved |= motion.Position.DistanceTo(_pressPosition) > ClickSlop;
				if (_grabbed >= 0)
					DragCorner(motion.ShiftPressed);
				else if (_pressMoved && _pressedButton == MouseButton.Left && _roomTool != RoomTool.Draw)
					SlidePattern(motion.Relative / _camera.Zoom);
				else if (_pressMoved)
					_camera.Position -= motion.Relative / _camera.Zoom;
			}
			UpdatePointer(motion.ShiftPressed);
		}
		else if (@event is InputEventKey key && key.Pressed && !key.Echo) {
			// While typing in a field, Escape just leaves the field.
			Control focused = GetViewport().GuiGetFocusOwner();
			if (key.Keycode == Key.Escape && focused != null)
				focused.ReleaseFocus();
			else if (_roomTool == RoomTool.Draw && DraftKey(key))
				return;
			else if (key.Keycode == Key.Escape && _roomTool != RoomTool.None)
				SetRoomTool(RoomTool.None);
			else if (key.Keycode == Key.Escape && !Standalone)
				GetTree().ChangeSceneToFile(TitleScenePath);
			else if (key.Keycode == Key.Z && key.CtrlPressed && _pattern == Pattern.PenroseRhombs)
				UndoFix();
		}
	}

	// A press and release without a drag.
	private void Click(MouseButton button) {
		Vector2 world = GetGlobalMousePosition();
		if (_roomTool == RoomTool.Draw) {
			if (button == MouseButton.Left)
				PlaceDraftCorner();
			else if (button == MouseButton.Right)
				TakeBackDraftCorner();
		}
		else if (_roomTool == RoomTool.Edit) {
			if (button == MouseButton.Right)
				RemoveCornerAt(world);
		}
		else if (ShowingRules) {
			if (button == MouseButton.Left)
				TurnTileAt(world);
			else if (button == MouseButton.Right)
				RotateCircleAt(world);
		}
	}

	private void UpdatePointer(bool free) {
		if (_roomTool == RoomTool.Draw) {
			UpdateDraftPoint(free);
			QueueRedraw();
		}
		else if (_roomTool == RoomTool.Edit && _grabbed < 0) {
			int handle = HandleAt(GetGlobalMousePosition());
			if (handle != _hoveredHandle) {
				_hoveredHandle = handle;
				QueueRedraw();
			}
		}
		UpdateHover();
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
		Rect2 padded = _paddedBounds;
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
		string kind = Info.Names[tile.Type];
		string where = tile.Placement switch {
			Placement.Whole => $"whole tile, {tile.Area:0} cm²",
			Placement.Cut => $"cut at the wall - {tile.InsideArea:0} of {tile.Area:0} cm² stays ({100.0f * tile.InsideArea / tile.Area:0}%){(tile.IsSmallCut ? ", a small cut" : "")}",
			_ => "outside the room",
		};
		string rules = _ruleBreakers.Contains(tile.BoardId) ? " Breaks the matching rules." : "";
		return $"{kind}: {where}.{rules}";
	}

	// --- Room outline ---------------------------------------------------------------

	// A drawn room's outline is drawn corner by corner - each click puts the next
	// corner down, and a click on the first one (or Enter) closes it - then edited by
	// dragging its corners about, dragging the middle of a wall to put a new corner in
	// it, and right-clicking a corner to take it out. Corners go on whole centimetres;
	// a wall that's nearly level, upright or at 45 degrees is made exactly so, and a
	// corner nearly in line with another's x or y is put in line with it - unless Shift
	// is held. While drawing, typing a length and pressing Enter puts the next corner
	// exactly that far on. Walls are never let cross.

	private void SetRoomTool(RoomTool tool) {
		_roomTool = tool;
		_draft.Clear();
		_typedLength = "";
		_grabbed = -1;
		_hoveredHandle = -1;
		_roomMessage = "";
		// A button keeping the focus would take Enter for itself.
		GetViewport().GuiReleaseFocus();
		UpdateRoomPanel();
		UpdatePointer(Input.IsKeyPressed(Key.Shift));
		QueueRedraw();
	}

	// Switching shape keeps both: the rectangle's size, and any outline drawn. The
	// first switch to a drawn room starts it as the rectangle, ready to edit.
	private void SetRoomShape(RoomShape shape) {
		bool fresh = shape == RoomShape.Drawn && _drawnCorners.Length < 3;
		if (fresh) {
			_drawnCorners = RoomCorners;
			_drawnAnchor = Anchor;
		}
		_roomShape = shape;
		_dirty = true;
		UpdateRoomGeometry();
		RebuildPanel();
		SetRoomTool(fresh ? RoomTool.Edit : RoomTool.None);
		FitView();
	}

	private string _roomMessage = ""; // a word on the last thing tried, under the tool's hint

	private void RoomMessage(string message) {
		_roomMessage = message;
		UpdateRoomPanel();
	}

	private bool IsClosing => _draft.Count >= 3 && _draftPoint == _draft[0];

	// Where the next corner would go, for the pointer where it is.
	private void UpdateDraftPoint(bool free) {
		Vector2 pointer = GetGlobalMousePosition();
		if (_typedLength != "" && _draft.Count > 0) {
			_draftPoint = TypedCorner(pointer, free);
			if (_draft.Count >= 3 && _draftPoint.DistanceTo(_draft[0]) < 0.05f)
				_draftPoint = _draft[0];
		}
		else if (_draft.Count >= 3 && pointer.DistanceTo(_draft[0]) * _camera.Zoom.X <= GrabPixels) {
			_draftPoint = _draft[0];
		}
		else {
			_draftPoint = Snapped(pointer, _draft.Count > 0 ? _draft[^1] : null, _draft, free);
		}
	}

	// A corner for the pointer at `point`: on whole centimetres, and unless `free`,
	// with the wall to it from `from` made level, upright or diagonal if it nearly is,
	// and lined up with any of `others` it's nearly in line with.
	private Vector2 Snapped(Vector2 point, Vector2? from, IReadOnlyList<Vector2> others, bool free) {
		Vector2 snapped = point.Round();
		if (free)
			return snapped;
		float near = AlignPixels / _camera.Zoom.X;
		if (from is Vector2 start && SnappedStep(point - start) is Vector2 step) {
			snapped = start + step * Mathf.Round((point - start).Dot(step) / step.LengthSquared());
			if (step.X == 0.0f)
				snapped.Y = LinedUp(snapped.Y, point.Y, others.Select(other => other.Y), near);
			else if (step.Y == 0.0f)
				snapped.X = LinedUp(snapped.X, point.X, others.Select(other => other.X), near);
			return snapped;
		}
		snapped.X = LinedUp(snapped.X, point.X, others.Select(other => other.X), near);
		snapped.Y = LinedUp(snapped.Y, point.Y, others.Select(other => other.Y), near);
		return snapped;
	}

	// A wall's way as a whole step - (±1, 0), (0, ±1) or (±1, ±1) - if it's within
	// AngleSnap of being level, upright or diagonal.
	private static Vector2? SnappedStep(Vector2 wall) {
		if (wall.Length() < 0.5f)
			return null;
		float degrees = Mathf.RadToDeg(wall.Angle());
		float eighths = Mathf.Round(degrees / 45.0f);
		if (Mathf.Abs(degrees - eighths * 45.0f) > AngleSnap)
			return null;
		Vector2 way = Vector2.FromAngle(Mathf.DegToRad(eighths * 45.0f));
		return new Vector2(Mathf.Round(way.X), Mathf.Round(way.Y));
	}

	// `value` moved onto whichever of `lines` the pointer is nearest, within `near`.
	private static float LinedUp(float value, float pointer, IEnumerable<float> lines, float near) {
		float best = value, nearest = near;
		foreach (float line in lines) {
			float distance = Mathf.Abs(line - pointer);
			if (distance <= nearest) {
				best = line;
				nearest = distance;
			}
		}
		return best;
	}

	// The next corner exactly the typed length on from the last, towards the pointer -
	// level, upright or diagonal if it's nearly so.
	private Vector2 TypedCorner(Vector2 pointer, bool free) {
		Vector2 from = _draft[^1];
		Vector2 way = !free && SnappedStep(pointer - from) is Vector2 step ? step.Normalized() : (pointer - from).Normalized();
		if (way == Vector2.Zero)
			way = Vector2.Right;
		return from + way * TypedLength;
	}

	private float TypedLength => float.TryParse(_typedLength.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float length) ? length : 0.0f;

	private void PlaceDraftCorner() {
		if (IsClosing) {
			FinishDrawing();
			return;
		}
		Vector2 corner = _draftPoint;
		if (_draft.Count > 0 && corner.DistanceTo(_draft[^1]) < 1.0f)
			return;
		if (CrossesDraft(corner)) {
			RoomMessage("Walls can't cross - put that corner somewhere else.");
			return;
		}
		_draft.Add(corner);
		_typedLength = "";
		_roomMessage = "";
		UpdateDraftPoint(Input.IsKeyPressed(Key.Shift));
		UpdateRoomPanel();
		QueueRedraw();
	}

	// Whether a wall from the last corner drawn to `corner` would meet the walls drawn
	// before it, or turn right back along the last.
	private bool CrossesDraft(Vector2 corner) {
		if (_draft.Count < 2)
			return false;
		Vector2 from = _draft[^1];
		for (int i = 0; i + 2 < _draft.Count; i++) {
			if (SegmentsMeet(_draft[i], _draft[i + 1], from, corner))
				return true;
		}
		return FoldsBack(_draft[^2], from, corner);
	}

	private void TakeBackDraftCorner() {
		if (_typedLength != "")
			_typedLength = "";
		else if (_draft.Count > 0)
			_draft.RemoveAt(_draft.Count - 1);
		_roomMessage = "";
		UpdateDraftPoint(Input.IsKeyPressed(Key.Shift));
		UpdateRoomPanel();
		QueueRedraw();
	}

	// Keys while drawing: a length to type, Enter, Backspace - whether it took the key.
	private bool DraftKey(InputEventKey key) {
		char typed = (char)key.Unicode;
		if (_draft.Count > 0 && !key.CtrlPressed && (char.IsDigit(typed) || typed == '.' || typed == ',')) {
			if (_typedLength.Length < 8)
				_typedLength += typed;
		}
		else if (key.Keycode == Key.Backspace) {
			if (_typedLength != "")
				_typedLength = _typedLength[..^1];
			else
				TakeBackDraftCorner();
		}
		else if (key.Keycode is Key.Enter or Key.KpEnter) {
			if (_typedLength != "") {
				UpdateDraftPoint(key.ShiftPressed);
				if (TypedLength >= 1.0f)
					PlaceDraftCorner();
				else
					_typedLength = "";
			}
			else if (_draft.Count >= 3) {
				FinishDrawing();
				return true;
			}
		}
		else if (key.Keycode == Key.Z && key.CtrlPressed) {
			TakeBackDraftCorner();
		}
		else {
			return false;
		}
		if (_roomTool == RoomTool.Draw) {
			UpdateDraftPoint(key.ShiftPressed);
			UpdateRoomPanel();
			QueueRedraw();
		}
		return true;
	}

	private void FinishDrawing() {
		if (!IsProperOutline(_draft)) {
			RoomMessage("That outline doesn't make a room - its walls meet, or it's too small.");
			return;
		}
		// The room's top-left goes to 0, 0 - and the pattern and the view move along
		// with it, so nothing moves on screen - and the pattern's anchor to the room's
		// middle, the pattern staying put.
		Rect2 bounds = BoundsOf(_draft.ToArray());
		Vector2 shift = -bounds.Position;
		_drawnAnchor = Anchor + shift;
		_drawnCorners = _draft.Select(corner => corner + shift).ToArray();
		_camera.Position += shift;
		_roomShape = RoomShape.Drawn;
		MoveAnchor(bounds.Size / 2.0f);
		_dirty = true;
		UpdateRoomGeometry();
		RebuildPanel();
		SetRoomTool(RoomTool.None);
	}

	// Moves a drawn room's anchor, and the pattern's offset with it, so the pattern
	// stays where it is on the floor - unless that would take the offset past
	// MaxPatternOffset.
	private void MoveAnchor(Vector2 anchor) {
		_patternOffset += (anchor - _drawnAnchor).Rotated(-Mathf.DegToRad(_rotationDegrees));
		if (_patternOffset.Length() > MaxPatternOffset)
			_patternOffset = _patternOffset.Normalized() * MaxPatternOffset;
		_drawnAnchor = anchor;
		_dirty = true;
	}

	// Once a drawn room's corners have moved off far enough to leave its anchor
	// outside it, the anchor goes back to the room's middle - else the pattern turns
	// about a point off in the distance, and has ever more of it to generate.
	private void KeepAnchorNear() {
		Rect2 bounds = BoundsOf(_drawnCorners);
		if (!bounds.Grow(_padding + 1.0f).HasPoint(_drawnAnchor))
			MoveAnchor(bounds.GetCenter());
	}

	// Whether an outline makes a room: three corners or more around some floor, its
	// walls meeting only where they join - none crossing or touching another, none
	// turning right back along the one before.
	private static bool IsProperOutline(IReadOnlyList<Vector2> outline) {
		int n = outline.Count;
		if (n < 3 || Mathf.Abs(PolygonMath.SignedArea(outline.ToArray())) < MinRoomArea)
			return false;
		for (int i = 0; i < n; i++) {
			Vector2 a = outline[i], b = outline[(i + 1) % n];
			if (a.DistanceTo(b) < 1.0f || FoldsBack(a, b, outline[(i + 2) % n]))
				return false;
			for (int j = i + 2; j < n; j++) {
				if ((j + 1) % n == i)
					continue;
				if (SegmentsMeet(a, b, outline[j], outline[(j + 1) % n]))
					return false;
			}
		}
		return true;
	}

	// Whether the walls a-b and b-c run back along each other.
	private static bool FoldsBack(Vector2 a, Vector2 b, Vector2 c) {
		Vector2 ab = (b - a).Normalized(), bc = (c - b).Normalized();
		return Mathf.Abs(ab.Cross(bc)) < 0.001f && ab.Dot(bc) < 0.0f;
	}

	// Whether two segments have any point in common, or nearly.
	private static bool SegmentsMeet(Vector2 a, Vector2 b, Vector2 c, Vector2 d) =>
		Geometry2D.SegmentIntersectsSegment(a, b, c, d).VariantType != Variant.Type.Nil
		|| PolygonMath.DistanceToSegment(a, c, d) < 0.01f || PolygonMath.DistanceToSegment(b, c, d) < 0.01f
		|| PolygonMath.DistanceToSegment(c, a, b) < 0.01f || PolygonMath.DistanceToSegment(d, a, b) < 0.01f;

	// The handle under the pointer at `world`: a corner (0 to n - 1), a wall's middle
	// (n to 2n - 1), or none (-1).
	private int HandleAt(Vector2 world) {
		int n = _drawnCorners.Length;
		float reach = GrabPixels / _camera.Zoom.X;
		int best = -1;
		for (int i = 0; i < n; i++) {
			float distance = world.DistanceTo(_drawnCorners[i]);
			if (distance <= reach) {
				best = i;
				reach = distance;
			}
		}
		if (best >= 0)
			return best;
		for (int i = 0; i < n; i++) {
			float distance = world.DistanceTo((_drawnCorners[i] + _drawnCorners[(i + 1) % n]) / 2.0f);
			if (distance <= reach) {
				best = n + i;
				reach = distance;
			}
		}
		return best;
	}

	// A press on a corner grabs it; on a wall's middle, puts a new corner there to drag.
	private void GrabHandle() {
		int handle = HandleAt(GetGlobalMousePosition());
		if (handle < 0)
			return;
		int n = _drawnCorners.Length;
		if (handle >= n) {
			int wall = handle - n;
			var corners = _drawnCorners.ToList();
			corners.Insert(wall + 1, (corners[wall] + corners[(wall + 1) % n]) / 2.0f);
			_drawnCorners = corners.ToArray();
			handle = wall + 1;
			_dirty = true;
			UpdateCornerFields();
		}
		_grabbed = _hoveredHandle = handle;
		QueueRedraw();
	}

	// Moves the grabbed corner to the pointer - as long as the walls still make a room.
	private void DragCorner(bool free) {
		Vector2[] corners = (Vector2[])_drawnCorners.Clone();
		Vector2[] others = corners.Where((_, i) => i != _grabbed).ToArray();
		Vector2 moved = Snapped(GetGlobalMousePosition(), null, others, free);
		if (moved == corners[_grabbed])
			return;
		corners[_grabbed] = moved;
		if (!IsProperOutline(corners))
			return;
		_drawnCorners = corners;
		_dirty = true;
		UpdateCornerFields();
	}

	private void DropCorner() {
		_grabbed = -1;
		KeepAnchorNear();
		_hoveredHandle = HandleAt(GetGlobalMousePosition());
		UpdateRoomPanel();
		QueueRedraw();
	}

	private void RemoveCornerAt(Vector2 world) {
		int corner = HandleAt(world);
		if (corner < 0 || corner >= _drawnCorners.Length)
			return;
		if (_drawnCorners.Length <= 3) {
			RoomMessage("A room needs three corners at least.");
			return;
		}
		Vector2[] corners = _drawnCorners.Where((_, i) => i != corner).ToArray();
		if (!IsProperOutline(corners)) {
			RoomMessage("Taking that corner out would make walls cross.");
			return;
		}
		_drawnCorners = corners;
		_dirty = true;
		_hoveredHandle = -1;
		_roomMessage = "";
		KeepAnchorNear();
		UpdateCornerFields();
		UpdateRoomPanel();
	}

	// A corner typed into the panel - taken if the walls still make a room.
	private void MoveCorner(int corner, Vector2 to) {
		if (corner >= _drawnCorners.Length)
			return;
		var corners = (Vector2[])_drawnCorners.Clone();
		corners[corner] = to;
		if (!IsProperOutline(corners)) {
			RoomMessage($"Corner {corner + 1} can't go there - walls would meet.");
			UpdateCornerFields();
			return;
		}
		_drawnCorners = corners;
		_dirty = true;
		_roomMessage = "";
		KeepAnchorNear();
		UpdateRoomPanel();
	}

	// The drawn outline's corners as numbers to type over, a row of x and y each -
	// made afresh when corners come or go, else just updated.
	private void UpdateCornerFields() {
		if (_cornerGrid == null || !IsInstanceValid(_cornerGrid))
			return;
		int n = _drawnCorners.Length;
		if (_cornerGrid.GetChildCount() != 3 * (n + 1)) {
			foreach (Node child in _cornerGrid.GetChildren()) {
				_cornerGrid.RemoveChild(child);
				child.QueueFree();
			}
			foreach (string header in new[] { "", "x", "y" })
				_cornerGrid.AddChild(new Label { Text = header, HorizontalAlignment = HorizontalAlignment.Center });
			for (int i = 0; i < n; i++) {
				int corner = i;
				_cornerGrid.AddChild(new Label { Text = $"{i + 1}" });
				_cornerGrid.AddChild(CornerField(value => MoveCorner(corner, new Vector2(value, _drawnCorners[corner].Y))));
				_cornerGrid.AddChild(CornerField(value => MoveCorner(corner, new Vector2(_drawnCorners[corner].X, value))));
			}
		}
		for (int i = 0; i < n; i++) {
			((SpinBox)_cornerGrid.GetChild(3 * (i + 1) + 1)).SetValueNoSignal(_drawnCorners[i].X);
			((SpinBox)_cornerGrid.GetChild(3 * (i + 1) + 2)).SetValueNoSignal(_drawnCorners[i].Y);
		}
	}

	private static SpinBox CornerField(Action<float> changed) {
		var field = new SpinBox {
			MinValue = -10000.0,
			MaxValue = 10000.0,
			Step = 0.1,
			Suffix = "cm",
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		field.ValueChanged += value => changed((float)value);
		return field;
	}

	// The Room section's buttons and notes, and the hint over the floor, as things are.
	private void UpdateRoomPanel() {
		if (_drawButton != null && IsInstanceValid(_drawButton))
			_drawButton.Text = _roomTool == RoomTool.Draw ? "Stop drawing" : "Draw new";
		if (_editButton != null && IsInstanceValid(_editButton))
			_editButton.Text = _roomTool == RoomTool.Edit ? "Done editing" : "Edit corners";
		string hint = _roomTool switch {
			RoomTool.Draw when _draft.Count == 0 => "Drawing the room: click its first corner.",
			RoomTool.Draw => "Click the next corner - or type a wall's length and press Enter. "
				+ (_draft.Count >= 3 ? "Click the first corner, or press Enter, to close the outline. " : "")
				+ "Walls snap level, upright and to 45°, and corners line up with others; hold Shift to place freely. Right-click or Backspace takes a corner back, Escape stops.",
			RoomTool.Edit => "Editing the room: drag a corner to move it, drag the + in a wall's middle to add a corner, right-click a corner to take it out. Corners line up with others; hold Shift to place freely. Escape when done.",
			_ => "",
		};
		if (_toolHint != null && IsInstanceValid(_toolHint)) {
			_toolHint.Text = _roomMessage == "" ? hint : $"{hint}\n{_roomMessage}";
			_toolHint.Visible = _roomTool != RoomTool.None;
			_toolHint.ResetSize(); // to fit the text - shorter text doesn't shrink a label by itself
		}
		if (_roomInfo != null && IsInstanceValid(_roomInfo)) {
			Vector2[] corners = RoomCorners;
			float around = 0.0f;
			for (int i = 0; i < corners.Length; i++)
				around += corners[i].DistanceTo(corners[(i + 1) % corners.Length]);
			_roomInfo.Text = $"Floor {Mathf.Abs(PolygonMath.SignedArea(corners)) / 10000.0f:0.00} m², {corners.Length} walls, {around / 100.0f:0.00} m all round."
				+ (_roomTool == RoomTool.None && _roomMessage != "" ? $"\n{_roomMessage}" : "");
		}
		UpdateSkirtingInfo();
	}

	// --- Skirting -------------------------------------------------------------------

	// The skirting runs along every wall but across the doorways, in boards of a
	// length: as many as it takes, a tenth more for the cuts, rounded up.
	private (float Walls, float Length, int Boards) Skirting() {
		float walls = Perimeter;
		float length = Mathf.Max(0.0f, walls - _doorways);
		int boards = Mathf.CeilToInt(length * (1.0f + SkirtingAllowance) / _boardLength - 0.0001f);
		return (walls, length, boards);
	}

	// The corners the skirting turns: inside ones, as in a rectangle's, and outside
	// ones, round a corner that juts into the room - each a mitre cut, or a corner
	// piece. A corner put in a straight wall isn't one.
	private (int Inside, int Outside) SkirtingCorners() {
		Vector2[] corners = RoomCorners;
		int n = corners.Length;
		float winding = Mathf.Sign(PolygonMath.SignedArea(corners));
		int inside = 0, outside = 0;
		for (int i = 0; i < n; i++) {
			Vector2 from = (corners[i] - corners[(i + n - 1) % n]).Normalized();
			Vector2 to = (corners[(i + 1) % n] - corners[i]).Normalized();
			float turn = from.Cross(to) * winding;
			if (Mathf.Abs(turn) < 0.001f && from.Dot(to) > 0.0f)
				continue;
			if (turn > 0.0f)
				inside++;
			else
				outside++;
		}
		return (inside, outside);
	}

	private void UpdateSkirtingInfo() {
		if (_skirtingInfo == null || !IsInstanceValid(_skirtingInfo))
			return;
		(float walls, float length, int boards) = Skirting();
		(int inside, int outside) = SkirtingCorners();
		string along = _doorways > 0.0f
			? $"{walls / 100.0f:0.00} m of wall less {Mathf.Min(_doorways, walls) / 100.0f:0.00} m of doorways"
			: "all round the walls";
		_skirtingInfo.Text = $"{length / 100.0f:0.00} m of skirting, {along}: {boards} board(s) of {_boardLength:0.#} cm, with a tenth more for the cuts. "
			+ $"{inside} inside corner(s), {outside} outside (jutting into the room).\n"
			+ "Doorways: the door openings' widths, added up - no skirting goes across them.";
	}

	// --- Panel ----------------------------------------------------------------------

	// Makes the panel afresh - for another pattern or room shape, or a loaded layout -
	// scrolled where it was.
	private void RebuildPanel() {
		int scrolled = _scroll != null && IsInstanceValid(_scroll) ? _scroll.ScrollVertical : 0;
		_panelLayer.QueueFree();
		BuildPanel();
		ScrollContainer scroll = _scroll;
		Callable.From(() => scroll.ScrollVertical = scrolled).CallDeferred();
	}

	private void BuildPanel() {
		// Whatever this pattern and room shape don't have stays null.
		_countLabels.Clear();
		_swatches[0] = _swatches[1] = null;
		_colorPickers[0] = _colorPickers[1] = null;
		_materialFields[0] = _materialFields[1] = null;
		_drawButton = _editButton = null;
		_cornerGrid = null;
		_ruleInfo = _status = null;

		_panelLayer = new CanvasLayer();
		AddChild(_panelLayer);
		var panel = new PanelContainer {
			AnchorLeft = 1.0f,
			AnchorRight = 1.0f,
			AnchorBottom = 1.0f,
			OffsetLeft = -PanelWidth,
		};
		_panelLayer.AddChild(panel);
		_scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
		panel.AddChild(_scroll);
		var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
		box.AddThemeConstantOverride("separation", 8);
		_scroll.AddChild(box);

		AddHeading(box, "Room Planner", 22);
		AddNote(box, "Plans a real floor: a pattern - Penrose, einstein hats or a classic parquet lay - of one or two tile types, oak and walnut to start with or any of ten woods, in any colors you like, laid into a room: a rectangle or any outline of straight walls you draw.");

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
		_layoutStatus = AddNote(box, "Keeps everything - room, pattern, where it lies, every fix, the woods and colors, and the view - to load back exactly as it was.");
		ListLayouts();

		AddHeading(box, "Pattern", 16);
		var patterns = new OptionButton {
			ClipText = true,
			FitToLongestItem = false,
			FocusMode = Control.FocusModeEnum.None,
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
		};
		foreach (Pattern pattern in Enum.GetValues<Pattern>())
			patterns.AddItem(Patterns[pattern].Name, (int)pattern);
		patterns.Selected = patterns.GetItemIndex((int)_pattern);
		patterns.ItemSelected += index => SetPattern((Pattern)patterns.GetItemId((int)index));
		box.AddChild(patterns);
		GridContainer sizeGrid = AddFieldGrid(box);
		switch (_pattern) {
			case Pattern.KitesAndDarts:
				AddNumberField(sizeGrid, "Long side", _kiteSide, 5.0f, 200.0f, 0.5f, value => ChangeTileSize(() => _kiteSide = value));
				break;
			case Pattern.AmmannBeenker:
				AddNumberField(sizeGrid, "Edge length", _squareEdge, 5.0f, 200.0f, 0.5f, value => ChangeTileSize(() => _squareEdge = value));
				break;
			case Pattern.Hats:
				AddNumberField(sizeGrid, "Short side", _hatSide, 2.0f, 60.0f, 0.5f, value => ChangeTileSize(() => _hatSide = value));
				break;
			case Pattern.BasketWeave:
				AddNumberField(sizeGrid, "Plank width", _basketWidth, 2.0f, 60.0f, 0.5f, value => ChangeTileSize(() => _basketWidth = value));
				AddChoiceField(sizeGrid, "Planks per square",Enumerable.Range(MinBasketPlanks, MaxBasketPlanks - MinBasketPlanks + 1).Select(n => n.ToString()).ToArray(),
					_basketPlanks - MinBasketPlanks, index => ChangeTileSize(() => _basketPlanks = MinBasketPlanks + index));
				break;
			case Pattern.PenroseRhombs:
				AddNumberField(sizeGrid, "Edge length", _edge, 5.0f, 200.0f, 0.5f, value => ChangeTileSize(() => _edge = value));
				break;
			default: // the plank patterns, which share their planks' size
				AddNumberField(sizeGrid, "Plank width", _plankWidth, 2.0f, 100.0f, 0.5f, value => ChangeTileSize(() => _plankWidth = value));
				AddNumberField(sizeGrid, "Plank length", _plankLength, 5.0f, 400.0f, 0.5f, value => ChangeTileSize(() => _plankLength = value));
				if (_pattern == Pattern.Herringbone) {
					AddChoiceField(sizeGrid, "Side by side", new[] { "1 plank (single)", "2 planks (double)", "3 planks (triple)" },
						_herringboneCourses - 1, index => ChangeTileSize(() => _herringboneCourses = index + 1));
				}
				else if (_pattern == Pattern.Chevron) {
					AddChoiceField(sizeGrid, "Ends cut at", ChevronAngles.Select(angle => $"{angle:0}° - points {2.0f * angle:0}°").ToArray(),
						Math.Max(0, Array.IndexOf(ChevronAngles, _chevronAngle)), index => ChangeTileSize(() => _chevronAngle = ChevronAngles[index]));
				}
				else if (_pattern == Pattern.Straight) {
					AddChoiceField(sizeGrid, "Row offset", StaggerNames,(int)_stagger, index => ChangeTileSize(() => _stagger = (Stagger)index));
				}
				break;
		}
		_shapeInfo = AddNote(box, "");
		UpdateShapeInfo();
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
		HBoxContainer searchButtons = AddButtonRow(box);
		_searchButton = AddButton(searchButtons, "", () => {
			if (_search != null)
				StopSearch("Stopped - the pattern stays where it was.");
			else
				StartSearch();
		});
		_searchButton.SizeFlagsStretchRatio = 2.0f;
		_putBackButton = AddButton(searchButtons, "Put back", PutBack);
		_searchInfo = AddNote(box, "");
		UpdateSearchPanel();

		AddHeading(box, "Tiles", 16);
		var tileGrid = new GridContainer { Columns = 3 };
		tileGrid.AddThemeConstantOverride("h_separation", 10);
		box.AddChild(tileGrid);
		foreach (string header in new[] { "", "Color", "Material" })
			tileGrid.AddChild(new Label { Text = header });
		for (int type = 0; type < TypeCount; type++) {
			int of = type;
			tileGrid.AddChild(new Label { Text = Info.Rows[of], CustomMinimumSize = new Vector2(70.0f, 0.0f) });
			var picker = new ColorPickerButton {
				Color = _colors[of],
				EditAlpha = false,
				CustomMinimumSize = new Vector2(0.0f, 28.0f),
				SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			};
			picker.ColorChanged += color => {
				_colors[of] = color;
				if (_swatches[of] != null)
					_swatches[of].Color = color;
				QueueRedraw();
			};
			tileGrid.AddChild(picker);
			_colorPickers[of] = picker;
			var material = new LineEdit { Text = _materials[of], SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
			material.TextChanged += text => _materials[of] = text.Trim();
			tileGrid.AddChild(material);
			_materialFields[of] = material;
		}

		AddHeading(box, "Wood", 16);
		var showWood = new CheckBox { Text = "Show the wood", ButtonPressed = _showWood, FocusMode = Control.FocusModeEnum.None };
		showWood.Toggled += on => {
			_showWood = on;
			QueueRedraw();
		};
		box.AddChild(showWood);
		GridContainer woodGrid = AddFieldGrid(box);
		string[] woodNames = Woods.Select(wood => wood.Name).ToArray();
		for (int type = 0; type < TypeCount; type++) {
			int of = type;
			AddChoiceField(woodGrid, Info.Rows[of], woodNames, Array.IndexOf(Woods, _woods[of].Species), index => ChooseWood(of, Woods[index]));
		}
		AddChoiceField(woodGrid, "Grain", new[] { "Along a side", "Along the long diagonal" }, (int)_grain, index => {
			_grain = (Grain)index;
			LayWood();
			QueueRedraw();
		});
		_woodNote = AddNote(box, WoodNote());

		AddHeading(box, "Room", 16);
		GridContainer roomGrid = AddFieldGrid(box);
		AddChoiceField(roomGrid, "Shape", new[] { "Rectangle", "Drawn outline" }, (int)_roomShape, index => SetRoomShape((RoomShape)index));
		if (_roomShape == RoomShape.Rectangle) {
			AddNumberField(roomGrid, "Width", _roomWidth, 20.0f, 5000.0f, 1.0f, value => ChangeRoom(() => _roomWidth = value));
			AddNumberField(roomGrid, "Depth", _roomDepth, 20.0f, 5000.0f, 1.0f, value => ChangeRoom(() => _roomDepth = value));
		}
		AddNumberField(roomGrid, "Padding", _padding, 0.0f, 500.0f, 1.0f, value => ChangeRoom(() => _padding = value));
		// The view stays as it is: the gap's worth zooming in on.
		AddNumberField(roomGrid, "Expansion gap", _wallGap, 0.0f, MaxWallGap, 0.1f, value => {
			_wallGap = value;
			_dirty = true;
		});
		if (_roomShape == RoomShape.Drawn) {
			HBoxContainer tools = AddButtonRow(box);
			_drawButton = AddButton(tools, "Draw new", () => SetRoomTool(_roomTool == RoomTool.Draw ? RoomTool.None : RoomTool.Draw));
			_editButton = AddButton(tools, "Edit corners", () => SetRoomTool(_roomTool == RoomTool.Edit ? RoomTool.None : RoomTool.Edit));
			// Kept from taking the focus, which would let Enter press them.
			_drawButton.FocusMode = _editButton.FocusMode = Control.FocusModeEnum.None;
			AddNote(box, "The corners, in cm - type over one to move it exactly.");
			_cornerGrid = new GridContainer { Columns = 3 };
			_cornerGrid.AddThemeConstantOverride("h_separation", 8);
			box.AddChild(_cornerGrid);
			UpdateCornerFields();
		}
		_roomInfo = AddNote(box, "");
		AddNote(box, "The expansion gap is how far short of the walls the floor stops - usually 1 to 1.5 cm, hidden by the skirting. The tiles are cut to it.");

		AddHeading(box, "Skirting", 16);
		GridContainer skirtingGrid = AddFieldGrid(box);
		AddNumberField(skirtingGrid, "Doorways", _doorways, 0.0f, 10000.0f, 1.0f, value => {
			_doorways = value;
			UpdateSkirtingInfo();
		});
		AddNumberField(skirtingGrid, "Board length", _boardLength, 30.0f, 600.0f, 1.0f, value => {
			_boardLength = value;
			UpdateSkirtingInfo();
		});
		_skirtingInfo = AddNote(box, "");
		UpdateSkirtingInfo();

		// The matching rules come with the Penrose rhombi only.
		if (_pattern == Pattern.PenroseRhombs) {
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
		}

		AddHeading(box, "Tiles needed", 16);
		var counts = new GridContainer { Columns = 4 };
		counts.AddThemeConstantOverride("h_separation", 14);
		box.AddChild(counts);
		foreach (string header in new[] { "", "Whole", "Cut", "Total" })
			counts.AddChild(new Label { Text = header });
		// A pattern of one tile type has just its row.
		foreach (string row in TypeCount == 1 ? new[] { "0" } : new[] { "0", "1", "All" }) {
			var name = new HBoxContainer();
			name.AddThemeConstantOverride("separation", 6);
			if (row != "All") {
				int type = row == "0" ? 0 : 1;
				_swatches[type] = new ColorRect {
					Color = _colors[type],
					CustomMinimumSize = new Vector2(14.0f, 14.0f),
					SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
				};
				name.AddChild(_swatches[type]);
				name.AddChild(new Label { Text = Info.Rows[type] });
			}
			else {
				name.AddChild(new Label { Text = "All" });
			}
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

		if (!Standalone)
			AddButton(box, "Back to Title", () => GetTree().ChangeSceneToFile(TitleScenePath));

		// Over the floor, at its top left: what the mouse does while the room's outline
		// is being drawn or edited.
		_toolHint = new Label {
			Position = new Vector2(16.0f, 16.0f),
			AutowrapMode = TextServer.AutowrapMode.WordSmart,
			CustomMinimumSize = new Vector2(560.0f, 0.0f),
			Visible = false,
		};
		var hintStyle = new StyleBoxFlat {
			BgColor = new Color(0.05f, 0.06f, 0.09f, 0.9f),
			ContentMarginLeft = 12.0f,
			ContentMarginRight = 12.0f,
			ContentMarginTop = 8.0f,
			ContentMarginBottom = 8.0f,
		};
		hintStyle.SetCornerRadiusAll(6);
		_toolHint.AddThemeStyleboxOverride("normal", hintStyle);
		_toolHint.AddThemeFontSizeOverride("font_size", 13);
		_toolHint.AddThemeColorOverride("font_color", Draft);
		_panelLayer.AddChild(_toolHint);

		UpdateRoomPanel();
		UpdateCounts();
		UpdateRuleInfo();
	}

	private void SetPattern(Pattern pattern) {
		if (pattern == _pattern)
			return;
		_pattern = pattern;
		_dirty = true;
		ForgetSearch();
		RebuildPanel();
	}

	// A tile type made of another wood: its photo, and the wood's own color and its
	// name as the material - either to change after as you like.
	private void ChooseWood(int type, Species wood) {
		_woods[type].Species = wood;
		_colors[type] = wood.Color;
		_materials[type] = wood.Name;
		// Setting them here doesn't call back.
		if (_colorPickers[type] != null)
			_colorPickers[type].Color = wood.Color;
		if (_materialFields[type] != null)
			_materialFields[type].Text = wood.Name;
		if (_swatches[type] != null)
			_swatches[type].Color = wood.Color;
		_woodNote.Text = WoodNote();
		LayWood(); // the photo's size, and which way its grain runs
		QueueRedraw();
	}

	// What the wood section says about the photos.
	private string WoodNote() {
		Species[] used = _woods.Take(TypeCount).Select(wood => wood.Species).Distinct().ToArray();
		string[] missing = used.Where(wood => PhotoOf(wood) == null).Select(wood => wood.Name.ToLowerInvariant()).ToArray();
		if (missing.Length > 0)
			return $"The photo of {string.Join(" and ", missing)} (res://textures/wood) couldn't be loaded - its tiles show their plain color.";
		string photos = used.Length == 1
			? $"A photo of real {used[0].Name.ToLowerInvariant()}, shaded to the color{(TypeCount == 1 ? "" : "s")} above"
			: $"Photos of real {used[0].Name.ToLowerInvariant()} ({Info.Words[0]}) and {used[1].Name.ToLowerInvariant()} ({Info.Words[1]}), shaded to the colors above";
		return $"{photos}. Choosing a wood gives its tiles the wood's own color, and its name as their material - change either after as you like. Along a side, the grain follows each tile's longest side - as tiles cut from a plank come out.";
	}

	private void ChangeTileSize(Action change) {
		change();
		UpdateShapeInfo();
		_dirty = true;
	}

	private void ChangeRoom(Action change) {
		change();
		_dirty = true;
		UpdateRoomGeometry();
		UpdateRoomPanel();
		FitView();
	}

	private void UpdateShapeInfo() {
		float root2 = Mathf.Sqrt(2.0f), root3 = Mathf.Sqrt(3.0f);
		switch (_pattern) {
			case Pattern.KitesAndDarts:
				_shapeInfo.Text = $"Kite: two sides of {_kiteSide:0.##} cm and two of {_kiteSide / Phi:0.##} cm, corners 72°, 72°, 72° and 144°, {TypeArea(0):0} cm²\n"
					+ $"Dart: two sides of {_kiteSide:0.##} cm and two of {_kiteSide / Phi:0.##} cm, corners 72°, 36°, 36° and 216° (the inward one), {TypeArea(1):0} cm²";
				break;
			case Pattern.AmmannBeenker:
				_shapeInfo.Text = $"Square: {_squareEdge:0.##} cm sides, {TypeArea(0):0} cm²\n"
					+ $"Rhombus: {_squareEdge:0.##} cm sides, corners 45° and 135°, height {_squareEdge / root2:0.0} cm, {TypeArea(1):0} cm²";
				break;
			case Pattern.Hats:
				_shapeInfo.Text = $"Hat: 13 sides, {_hatSide:0.##}, {_hatSide * root3:0.##} and {2.0f * _hatSide:0.##} cm long, {TypeArea(0):0} cm²\n"
					+ "Mirrored hat: the same, turned over - tiles with a top face (wood, say) need cutting as a mirror image.";
				break;
			case Pattern.Herringbone:
				string courses = _herringboneCourses switch { 2 => " - two side by side", 3 => " - three side by side", _ => "" };
				_shapeInfo.Text = $"Planks {PlankWidth:0.##} × {PlankLength:0.##} cm, {TypeArea(0):0} cm²{courses}: the A planks run one way, the B planks the other.";
				if (_herringboneCourses * PlankWidth >= PlankLength) {
					_shapeInfo.Text += _herringboneCourses == 1
						? "\nSquare planks make no herringbone - make them longer than they're wide."
						: $"\n{_herringboneCourses} planks side by side are as wide as they're long, or wider - herringbone wants them over {_herringboneCourses} times as long as wide.";
				}
				break;
			case Pattern.Chevron:
				_shapeInfo.Text = $"Planks {PlankWidth:0.##} cm wide, parallelograms {PlankLength:0.##} cm along their long sides, ends {ChevronEnd:0.##} cm cut at {_chevronAngle:0}°, {TypeArea(0):0} cm²\n"
					+ $"The B planks are A's mirror image - they meet in points of {2.0f * _chevronAngle:0}°.";
				break;
			case Pattern.Straight:
				_shapeInfo.Text = $"Planks {PlankWidth:0.##} × {PlankLength:0.##} cm, {TypeArea(0):0} cm², {JointsText}.";
				break;
			case Pattern.BasketWeave:
				_shapeInfo.Text = $"Planks {_basketWidth:0.##} × {BasketLength:0.##} cm, {TypeArea(0):0} cm², {_basketPlanks} side by side to each {BasketLength:0.##} cm square: the A planks run one way, the B planks the other.";
				break;
			case Pattern.Ladder:
				_shapeInfo.Text = $"Planks {PlankWidth:0.##} × {PlankLength:0.##} cm, {TypeArea(0):0} cm², for rails and rungs alike: the rails run end to end, the rungs across between them.";
				break;
			case Pattern.Windmill:
				_shapeInfo.Text = HasNoInserts
					? $"Square planks, {PlankWidth:0.##} cm, {TypeArea(0):0} cm², leave no room for inserts - make the planks longer than they're wide."
					: $"Planks {PlankWidth:0.##} × {PlankLength:0.##} cm, {TypeArea(0):0} cm², four round each insert\nInsert: {InsertSide:0.##} cm square, {TypeArea(1):0} cm²";
				break;
			default:
				// A rhombus's height - the distance between its parallel sides - is its
				// edge times the sine of its corner angle.
				float thickHeight = _edge * Mathf.Sin(Mathf.DegToRad(72.0f));
				float thinHeight = _edge * Mathf.Sin(Mathf.DegToRad(36.0f));
				_shapeInfo.Text = $"Thick: 72°/108°, height {thickHeight:0.0} cm, {_edge * thickHeight:0} cm²\nThin: 36°/144°, height {thinHeight:0.0} cm, {_edge * thinHeight:0} cm²";
				break;
		}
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
		if (_ruleInfo == null)
			return;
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

	private void ShowStatus(string text) {
		if (_status != null)
			_status.Text = text;
	}

	private void UpdateCounts() {
		var whole = new int[2];
		var cut = new int[2];
		var laid = new float[2]; // cm² of floor each type covers
		int smallCuts = 0;
		foreach (FloorTile tile in _floor) {
			if (tile.Placement == Placement.Whole)
				whole[tile.Type]++;
			else if (tile.Placement == Placement.Cut)
				cut[tile.Type]++;
			if (tile.IsSmallCut)
				smallCuts++;
			laid[tile.Type] += tile.InsideArea;
		}
		void Row(string row, int wholeTiles, int cutTiles) {
			// A pattern of one tile type has no rows for a second, or for all.
			if (!_countLabels.ContainsKey($"{row}Whole"))
				return;
			_countLabels[$"{row}Whole"].Text = wholeTiles.ToString();
			_countLabels[$"{row}Cut"].Text = cutTiles.ToString();
			_countLabels[$"{row}Total"].Text = (wholeTiles + cutTiles).ToString();
		}
		Row("0", whole[0], cut[0]);
		Row("1", whole[1], cut[1]);
		Row("All", whole[0] + whole[1], cut[0] + cut[1]);
		int total0 = whole[0] + cut[0], total1 = whole[1] + cut[1];
		_ratioInfo.Text = total1 > 0 ? $"{Info.RatioName} = {(float)total0 / total1:0.00} : 1 by count" : "";
		_ratioInfo.Visible = total1 > 0;

		if (_tooManyTiles) {
			_summary.Text = $"Too many tiles to lay out (over {MaxTiles}) - try bigger tiles or a smaller room.";
			return;
		}
		string areaRatio = laid[1] > 0.0f ? $" - {laid[0] / laid[1]:0.00} : 1 by area" : "";
		string covered = TypeCount == 1
			? $"{Info.Words[0]} {laid[0] / 10000.0f:0.00} m²"
			: $"{Info.Words[0]} {laid[0] / 10000.0f:0.00} m², {Info.Words[1]} {laid[1] / 10000.0f:0.00} m²{areaRatio}";
		string floor = _wallGap > 0.0f
			? $"Floor {_roomArea / 10000.0f:0.00} m², {_layArea / 10000.0f:0.00} m² of it inside the {_wallGap:0.#} cm expansion gap"
			: $"Floor {_roomArea / 10000.0f:0.00} m²";
		_summary.Text = $"{floor}: {covered}.\n"
			+ $"{LongRunNote}\n"
			+ $"Small cuts (under {SmallCutShare * 100.0f:0}% of a tile, shown red): {smallCuts}.\n"
			+ "Every cut piece is counted as a whole tile; off-cuts aren't reused.";
	}

	// How the two tile types work out over a floor far bigger than any room.
	private string LongRunNote => _pattern switch {
		// Kites are the golden ratio times as big as darts, as thick rhombi are thin
		// ones, so where they outnumber them by the golden ratio they cover its square
		// times the area.
		Pattern.KitesAndDarts => $"On a big floor kite : dart tends to the golden ratio, {Phi:0.000} : 1 ({Phi * Phi:0.000} : 1 by area).",
		Pattern.AmmannBeenker => $"On a big floor square : rhombus tends to 1 : √2, {1.0f / Mathf.Sqrt(2.0f):0.000} : 1 - the same area of each.",
		Pattern.Hats => $"On a big floor hat : mirrored tends to φ⁴, {Mathf.Pow(Phi, 4.0f):0.000} : 1 - about one hat in eight is mirrored.",
		Pattern.Herringbone or Pattern.Chevron or Pattern.BasketWeave => $"{Info.Name} takes as many A planks as B planks, give or take a few along the walls.",
		Pattern.Straight => _stagger == Stagger.Wild
			? "Laid wild, the cut-off end of each row usually starts the next - so fewer planks are needed than counted here."
			: "Off-cuts from the row ends can often be used at other row ends - so fewer planks may be needed than counted here.",
		Pattern.Ladder => $"On a big floor rails : rungs tends to the planks' width : length, {LongRunRatio:0.000} : 1, by count and by area alike.",
		Pattern.Windmill => HasNoInserts
			? "Square planks leave no inserts."
			: $"Four planks to each insert - planks : inserts by area {4.0f * TypeArea(0) / TypeArea(1):0.00} : 1.",
		_ => $"On a big Penrose floor thick : thin tends to the golden ratio, {Phi:0.000} : 1 ({Phi * Phi:0.000} : 1 by area).",
	};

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

	private static void AddChoiceField(GridContainer grid, string label, string[] choices, int selected, Action<int> changed) {
		grid.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(100.0f, 0.0f) });
		var options = new OptionButton {
			ClipText = true,
			FitToLongestItem = false,
			SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
			FocusMode = Control.FocusModeEnum.None,
		};
		foreach (string choice in choices)
			options.AddItem(choice);
		options.Selected = selected;
		options.ItemSelected += index => changed((int)index);
		grid.AddChild(options);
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

	// --- Finding a good position -----------------------------------------------------

	// Where the pattern lies under the room decides what's cut along the walls. The
	// search tries it slid to a grid of places round where it lies, a tile's reach
	// either way, then to a finer grid round the best of those - turned as it is - and
	// slides it to the best of all: the fewest small cuts; of places alike in that, the
	// fewest tiles on the floor breaking the matching rules (if they're showing), then
	// the fewest tiles to buy, then the biggest smallest cut piece. The pattern's
	// generated once, far enough out for every place - each place is that stretch of it
	// moved, much quicker than generating it there afresh (the Penrose rhombi's take a
	// while, far out in the pattern). It tries places for a share of each frame, so the
	// planner keeps responding, and stops if the plan changes.

	private const int SearchSteps = 13;          // the first grid's places each way
	private const int RefineSteps = 7;           // the finer grid's
	private const ulong SearchFrameUsec = 25000; // a frame's share of the searching

	private const string SearchHint = "Find a good position tries the pattern slid to a couple of hundred places near where it lies, turned as it is, and slides it to where it leaves the fewest small cuts - then the fewest tiles to buy.";

	// How the floor comes out with the pattern in one place.
	private struct PositionScore {
		public int SmallCuts;
		public int RuleBreakers; // on the floor - counted only if the search counts them
		public int ToBuy;
		public float Thinnest;   // the smallest cut piece's share of its tile, 1 if nothing's cut

		// Whether this is the better place: compared item by item, in order.
		public bool Beats(PositionScore other) =>
			SmallCuts != other.SmallCuts ? SmallCuts < other.SmallCuts
			: RuleBreakers != other.RuleBreakers ? RuleBreakers < other.RuleBreakers
			: ToBuy != other.ToBuy ? ToBuy < other.ToBuy
			: Thinnest > other.Thinnest + 0.0001f;
	}

	private sealed class PositionSearch {
		public Vector2 From; // where the pattern lay (_patternOffset)
		public PositionScore FromScore;
		public Vector2 Best;
		public PositionScore BestScore;
		public bool CountRules;
		public float Step;     // between the first grid's places
		public bool Refined;   // on to the finer grid
		public readonly Queue<Vector2> Places = new Queue<Vector2>();
		public int Tried, Total;
		public List<BoardTile> Board;      // the pattern, where it lay, reaching out past every place
		public HashSet<int> RuleBreakers;  // its tiles that break the rules, if they're counted
	}

	private void StartSearch() {
		// From the plan as it is this moment.
		if (_dirty)
			Regenerate();
		if (_tooManyTiles || _floor.Count == 0) {
			_searchMessage = "Nothing to search - no tiles are laid.";
			UpdateSearchPanel();
			return;
		}
		var search = new PositionSearch {
			From = _patternOffset,
			Best = _patternOffset,
			CountRules = ShowingRules,
			Step = 2.0f * TileReach / (SearchSteps - 1),
			Tried = 1,
			Total = SearchSteps * SearchSteps + RefineSteps * RefineSteps - 1,
		};
		search.FromScore = search.BestScore = ScoreFloor(search.CountRules);
		// The finer grid reaches a step past the first; a place is that far each way,
		// and the pattern turns, so it's moved up to √2 times as far.
		List<BoardTile> board = _board;
		List<BoardVertex> vertices = _vertices;
		GenerateBoard((TileReach + search.Step) * Mathf.Sqrt2);
		search.Board = _board;
		search.RuleBreakers = search.CountRules ? FindRuleBreakers() : new HashSet<int>();
		_board = board;
		_vertices = vertices;
		AddPlaces(search, search.From, SearchSteps, search.Step);
		_search = search;
		_searchMessage = "Trying places...";
		UpdateSearchPanel();
	}

	// A square grid of places, `steps` each way and `spacing` apart, round `middle` -
	// which has been tried already.
	private static void AddPlaces(PositionSearch search, Vector2 middle, int steps, float spacing) {
		int half = steps / 2;
		for (int y = -half; y <= half; y++) {
			for (int x = -half; x <= half; x++) {
				if (x != 0 || y != 0)
					search.Places.Enqueue(middle + new Vector2(x, y) * spacing);
			}
		}
	}

	private void StepSearch() {
		PositionSearch search = _search;
		ulong start = Time.GetTicksUsec();
		while (search.Places.Count > 0 && Time.GetTicksUsec() - start < SearchFrameUsec) {
			Vector2 place = search.Places.Dequeue();
			search.Tried++;
			// The pattern only goes so far (see MaxPatternOffset).
			if (place.Length() > MaxPatternOffset)
				continue;
			PositionScore score = ScoreAt(search, place);
			if (score.Beats(search.BestScore)) {
				search.Best = place;
				search.BestScore = score;
			}
		}
		if (search.Places.Count == 0 && !search.Refined) {
			// The finer grid reaches the first grid's places either side of the best.
			search.Refined = true;
			AddPlaces(search, search.Best, RefineSteps, search.Step / (RefineSteps / 2));
		}
		if (search.Places.Count == 0) {
			FinishSearch();
			return;
		}
		_searchMessage = $"Trying places: {search.Tried} of {search.Total}. Best so far: {ScoreText(search.BestScore, search.CountRules)}.";
		UpdateSearchPanel();
	}

	// How the floor comes out with the pattern slid to `place` - the search's stretch
	// of it moved there, laid out and counted, and the floor put back as it was, so
	// that none of it is ever drawn.
	private PositionScore ScoreAt(PositionSearch search, Vector2 place) {
		Vector2 offset = _patternOffset;
		List<BoardTile> board = _board;
		HashSet<int> ruleBreakers = _ruleBreakers;
		int hovered = _hovered;
		FloorTile[] floor = _floor.ToArray();

		_patternOffset = place;
		_board = search.Board;
		_ruleBreakers = search.RuleBreakers;
		BuildFloor(place - search.From);
		PositionScore score = ScoreFloor(search.CountRules);

		_patternOffset = offset;
		_board = board;
		_ruleBreakers = ruleBreakers;
		_hovered = hovered;
		_floor.Clear();
		_floor.AddRange(floor);
		return score;
	}

	// How the floor laid out now does.
	private PositionScore ScoreFloor(bool countRules) {
		var score = new PositionScore { Thinnest = 1.0f };
		foreach (FloorTile tile in _floor) {
			if (tile.Placement == Placement.Outside)
				continue;
			score.ToBuy++;
			if (tile.IsSmallCut)
				score.SmallCuts++;
			if (tile.Placement == Placement.Cut)
				score.Thinnest = Mathf.Min(score.Thinnest, tile.InsideArea / tile.Area);
			if (countRules && _ruleBreakers.Contains(tile.BoardId))
				score.RuleBreakers++;
		}
		return score;
	}

	// Slides the pattern to the best place found - laid out there afresh, which is
	// what's reported, and kept only if it's better than where the pattern lay. (The
	// rules can come out a little differently with the pattern generated afresh.)
	private void FinishSearch() {
		PositionSearch search = _search;
		_search = null;
		if (search.BestScore.Beats(search.FromScore)) {
			_patternOffset = search.Best;
			Regenerate();
			PositionScore from = search.FromScore, to = ScoreFloor(search.CountRules);
			if (to.Beats(from)) {
				_searchedFrom = search.From;
				var changes = new List<string> { $"small cuts {from.SmallCuts} → {to.SmallCuts}" };
				if (search.CountRules)
					changes.Add($"tiles breaking the rules {from.RuleBreakers} → {to.RuleBreakers}");
				changes.Add($"tiles to buy {from.ToBuy} → {to.ToBuy}");
				if (from.SmallCuts == to.SmallCuts && from.RuleBreakers == to.RuleBreakers && from.ToBuy == to.ToBuy)
					changes.Add($"the smallest cut piece {100.0f * from.Thinnest:0}% → {100.0f * to.Thinnest:0}% of its tile");
				_searchMessage = $"Slid the pattern {search.From.DistanceTo(search.Best):0.#} cm: {string.Join(", ", changes)}. Put back takes it back.";
				UpdateSearchPanel();
				return;
			}
			_patternOffset = search.From;
			Regenerate();
		}
		_searchMessage = $"Nowhere near does better than where it lies: {ScoreText(search.FromScore, search.CountRules)}.";
		UpdateSearchPanel();
	}

	private static string ScoreText(PositionScore score, bool countRules) =>
		$"{score.SmallCuts} small cut(s){(countRules ? $", {score.RuleBreakers} tile(s) breaking the rules" : "")}, {score.ToBuy} tiles to buy";

	private void StopSearch(string message) {
		_search = null;
		_searchMessage = message;
		UpdateSearchPanel();
	}

	// Slides the pattern back to where it lay before the search slid it.
	private void PutBack() {
		if (_searchedFrom == null || _search != null)
			return;
		_patternOffset = _searchedFrom.Value;
		_searchedFrom = null;
		_dirty = true;
		_searchMessage = "Put the pattern back where it lay before the search.";
		UpdateSearchPanel();
	}

	// Another pattern, or another plan: the search, and where it started, are of
	// another plan.
	private void ForgetSearch() {
		_search = null;
		_searchedFrom = null;
		_searchMessage = SearchHint;
	}

	private void UpdateSearchPanel() {
		if (_searchButton == null || !IsInstanceValid(_searchButton))
			return;
		_searchButton.Text = _search == null ? "Find a good position" : $"Stop searching ({100 * _search.Tried / _search.Total}%)";
		_putBackButton.Disabled = _search != null || _searchedFrom == null;
		_searchInfo.Text = _searchMessage;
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

	private TypeTotals Totals(int type) {
		var totals = new TypeTotals();
		foreach (FloorTile tile in _floor) {
			if (tile.Type != type || tile.Placement == Placement.Outside)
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

	// One tile of a type, as it's cut: its corners going round, turned so that its
	// first longest side runs along x and moved to start at 0, 0 - with each side's
	// length, from the first corner to the next, and the angle inside each corner.
	private sealed class TileGeometry {
		public Vector2[] Outline;
		public float[] Sides;
		public float[] Angles; // degrees
	}

	// Taken from a tile of the type in the pattern laid out, so it's exactly what's
	// on the floor; null if there's none.
	private TileGeometry TypeGeometry(int type) {
		BoardTile example = _board.FirstOrDefault(tile => (tile.IsThin ? 1 : 0) == type);
		if (example == null)
			return null;
		Vector2[] corners = example.Corners;
		int n = corners.Length;
		float longest = 0.0f;
		for (int i = 0; i < n; i++)
			longest = Mathf.Max(longest, corners[i].DistanceTo(corners[(i + 1) % n]));
		int first = Enumerable.Range(0, n).First(i => corners[i].DistanceTo(corners[(i + 1) % n]) > longest * 0.999f);
		float turn = -(corners[(first + 1) % n] - corners[first]).Angle();
		var outline = new Vector2[n];
		for (int i = 0; i < n; i++)
			outline[i] = (corners[(first + i) % n] - corners[first]).Rotated(turn);
		Vector2 least = BoundsOf(outline).Position;
		for (int i = 0; i < n; i++)
			outline[i] -= least;
		var geometry = new TileGeometry { Outline = outline, Sides = new float[n], Angles = new float[n] };
		float winding = Mathf.Sign(PolygonMath.SignedArea(outline));
		for (int i = 0; i < n; i++) {
			Vector2 previous = outline[(i + n - 1) % n], here = outline[i], next = outline[(i + 1) % n];
			geometry.Sides[i] = here.DistanceTo(next);
			geometry.Angles[i] = Mathf.RadToDeg(Mathf.Pi - winding * (here - previous).AngleTo(next - here));
		}
		return geometry;
	}

	private string[] Assumptions() {
		var assumptions = new List<string> {
			"Every tile that has to be cut is counted as one whole tile to buy; off-cuts are not reused anywhere else.",
			"No spare tiles and no allowance for breakage or cutting mistakes are included.",
			_wallGap > 0.0f
				? FormattableString.Invariant($"The floor stops {_wallGap:0.0#} cm short of every wall - an expansion gap, hidden under the skirting - and tiles are cut along that line; no joint width between tiles is modeled.")
				: "Tiles are cut exactly at the wall lines: no expansion gap or joint width between tiles is modeled.",
			FormattableString.Invariant($"A small cut keeps less than {SmallCutShare * 100.0f:0}% of its tile - fiddly to cut and easy to break."),
		};
		assumptions.AddRange(_pattern switch {
			Pattern.KitesAndDarts => new[] { "Across a large floor kites outnumber darts by the golden ratio (about 1.618 : 1); one room deviates a little from it." },
			Pattern.AmmannBeenker => new[] { "Across a large floor there are about 0.707 squares to each rhombus (1 : √2), the two covering equal areas; one room deviates a little from it." },
			Pattern.Hats => new[] {
				"Across a large floor about one hat in eight is mirrored (hats to mirrored hats about 6.854 : 1); one room deviates from it.",
				"A mirrored hat is a hat turned over. Tiles with a distinct top face, such as wood, can't be turned over, so mirrored hats have to be cut as mirror images - a tile shape of their own.",
			},
			Pattern.Herringbone => new[] {
				"A and B planks are the same size, laid at right angles to each other. In tongue-and-groove herringbone parquet they are the left- and right-handed planks sold as A and B; plain planks or tiles serve as both. There are as many of each, give or take a few along the walls."
					+ (_herringboneCourses > 1 ? $" They are laid {_herringboneCourses} side by side ({(_herringboneCourses == 2 ? "double" : "triple")} herringbone)." : ""),
			},
			Pattern.Chevron => new[] {
				FormattableString.Invariant($"Chevron planks are parallelograms, their ends cut at {_chevronAngle:0}° to their long sides, so the chevrons' points are {2.0f * _chevronAngle:0}°. The B planks are the A planks' mirror image: chevron parquet is sold as A and B planks, ready cut; plain planks would need their ends cut at {_chevronAngle:0}°, for B planks the other way."),
				"There are as many A planks as B planks, give or take a few along the walls.",
			},
			Pattern.Straight => new[] {
				$"All the planks are the same, laid end to end in rows, {JointsText}.",
				"In a straight lay the off-cut from the end of one row usually starts another, so fewer planks are needed than counted here: flooring for a straight lay is usually reckoned as the floor area plus 5-10% for cutting.",
			},
			Pattern.BasketWeave => new[] { $"A and B planks are the same size, {_basketPlanks} of them side by side to a square, the squares running one way and the other in turn. There are as many of each, give or take a few along the walls." },
			Pattern.Ladder => new[] { "Rails and rungs are the same planks: the rails end to end in rows, each row's joints half a plank on from the last's, with the rungs side by side across between them - a row of rungs as deep as a plank is long." },
			Pattern.Windmill => new[] { HasNoInserts
				? "The planks are square, so there are no inserts: four planks make each square of the grid."
				: "Four planks lie round each square insert - a tile of its own, as long on each side as a plank's length less its width - making squares as long on each side as a plank's length plus its width, laid in a grid." },
			_ => new[] { "Across a large Penrose floor thick and thin tiles occur in the golden ratio (about 1.618 : 1); one room deviates a little from it." },
		});
		return assumptions.ToArray();
	}

	// How a straight lay's joints are staggered, in a sentence.
	private string JointsText => _stagger == Stagger.Wild
		? "each row's joints on from the last's by anything from a quarter to three quarters of a plank, at random"
		: $"each row's joints {StaggerNames[(int)_stagger].ToLowerInvariant()} on from the last's";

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

	// Adding zero turns a rounded -0 into 0.
	private static double Round(float value, int digits) => Math.Round(value, digits) + 0.0;

	// What the export calls each wall: a rectangle's by where it is as drawn, a drawn
	// room's by number, going round from its first corner.
	private string WallName(int wall) => IsDrawn ? $"wall {wall + 1}" : new[] { "top", "right", "bottom", "left" }[wall];

	private float Perimeter {
		get {
			Vector2[] corners = RoomCorners;
			float around = 0.0f;
			for (int i = 0; i < corners.Length; i++)
				around += corners[i].DistanceTo(corners[(i + 1) % corners.Length]);
			return around;
		}
	}

	// Each tile type's totals, and all of them together.
	private TypeTotals[] AllTotals() => Enumerable.Range(0, TypeCount).Select(Totals).ToArray();

	private float BoughtArea(TypeTotals[] totals) => Enumerable.Range(0, totals.Length).Sum(type => totals[type].ToBuy * TypeArea(type));

	private Godot.Collections.Dictionary PlanData(bool withLayout) {
		TypeTotals[] totals = AllTotals();
		float bought = BoughtArea(totals);
		float laid = totals.Sum(t => t.LaidArea);
		string room = IsDrawn ? $"a room of {RoomCorners.Length} straight walls" : "a rectangular room";
		var data = new Godot.Collections.Dictionary {
			{ "about", $"A floor plan from the Room Planner in Squidy Defence: {room}, tiled with {Info.Described}. For a shopping list use tile_types (what each tile is, and how many to buy), totals, and skirting (the boards along the walls); cut_pieces lists every tile that has to be cut to fit along the walls." },
			{ "exported_at", DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) },
			{ "units", new Godot.Collections.Dictionary {
				{ "length", "cm" },
				{ "area", "m² for keys ending in _m2, cm² for keys ending in _cm2" },
				{ "angle", "degrees" },
				{ "coordinates", IsDrawn
					? "cm in the planner's frame, x to the right and y down as drawn - the frame room.corners_cm gives the walls in"
					: "cm from the room's top-left corner as drawn in the planner: x along the width, y along the depth" },
			} },
			{ "room", RoomData() },
			{ "layout", LayoutData() },
			{ "tile_types", new Godot.Collections.Array(Enumerable.Range(0, totals.Length).Select(type => (Variant)TypeData(type, totals[type]))) },
			{ "totals", new Godot.Collections.Dictionary {
				{ "whole_tiles", totals.Sum(t => t.Whole) },
				{ "tiles_to_cut", totals.Sum(t => t.Cut) },
				{ "tiles_to_buy", totals.Sum(t => t.ToBuy) },
				{ "small_cuts", totals.Sum(t => t.SmallCuts) },
				{ "floor_area_covered_m2", Round(laid / 10000.0f, 3) },
				{ "tile_area_bought_m2", Round(bought / 10000.0f, 3) },
				{ "offcut_waste_m2", Round((bought - laid) / 10000.0f, 3) },
				{ "offcut_waste_share", Round((bought - laid) / bought, 3) },
			} },
			{ "skirting", SkirtingData() },
		};
		if (_pattern == Pattern.PenroseRhombs) {
			data["matching_rules"] = new Godot.Collections.Dictionary {
				{ "tiles_breaking_rules_on_floor", _floor.Count(tile => tile.Placement != Placement.Outside && _ruleBreakers.Contains(tile.BoardId)) },
				{ "hand_fixes", _fixes.Count },
				{ "note", "Only matters if the matching rules' decorative arcs are reproduced on the tiles (as inlays, say); plain tiles don't show them." },
			};
		}
		data["assumptions"] = new Godot.Collections.Array(Assumptions().Select(text => Variant.From(text)));
		data["cut_pieces"] = CutPiecesData();
		if (withLayout)
			data["floor_tiles"] = FloorTilesData();
		return data;
	}

	private Godot.Collections.Dictionary RoomData() {
		Vector2[] corners = RoomCorners;
		var walls = new Godot.Collections.Array();
		for (int i = 0; i < corners.Length; i++) {
			Vector2 from = corners[i], to = corners[(i + 1) % corners.Length];
			walls.Add(new Godot.Collections.Dictionary {
				{ "wall", WallName(i) },
				{ "from_cm", PointData(from, 1) },
				{ "to_cm", PointData(to, 1) },
				{ "length_cm", Round(from.DistanceTo(to), 1) },
			});
		}
		Rect2 bounds = BoundsOf(corners);
		var room = new Godot.Collections.Dictionary {
			{ "shape", IsDrawn ? "polygon" : "rectangle" },
			{ "width_cm", Round(bounds.Size.X, 1) },
			{ "depth_cm", Round(bounds.Size.Y, 1) },
			{ "floor_area_m2", Round(Mathf.Abs(PolygonMath.SignedArea(corners)) / 10000.0f, 3) },
			{ "perimeter_cm", Round(Perimeter, 1) },
			{ "expansion_gap_cm", Round(_wallGap, 2) },
			{ "laid_floor_area_m2", Round(_layArea / 10000.0f, 3) },
			{ "corners_cm", PointsData(corners, 1) },
			{ "walls", walls },
		};
		if (IsDrawn)
			room["note"] = "An outline of straight walls drawn in the planner, its corners going round in order; width_cm and depth_cm are the size of the box around it.";
		room["expansion_gap_note"] = "The floor stops expansion_gap_cm short of every wall (0: it reaches the walls); laid_floor_area_m2 is the area inside that line, which the tiles cover.";
		return room;
	}

	private Godot.Collections.Dictionary SkirtingData() {
		(float walls, float length, int boards) = Skirting();
		(int inside, int outside) = SkirtingCorners();
		return new Godot.Collections.Dictionary {
			{ "wall_length_cm", Round(walls, 1) },
			{ "doorways_cm", Round(Mathf.Min(_doorways, walls), 1) },
			{ "skirting_length_cm", Round(length, 1) },
			{ "board_length_cm", Round(_boardLength, 1) },
			{ "cutting_allowance_share", Round(SkirtingAllowance, 2) },
			{ "boards_to_buy", boards },
			{ "inside_corners", inside },
			{ "outside_corners", outside },
			{ "note", "Skirting runs along every wall except across the doorways (doorways_cm: the door openings' widths, added up). boards_to_buy is skirting_length_cm plus cutting_allowance_share for the cuts, in boards of board_length_cm, rounded up. Inside corners are ordinary room corners; outside corners jut into the room. Each corner takes a mitre cut, or a corner piece in clip-on systems." },
		};
	}

	private Godot.Collections.Dictionary LayoutData() {
		var layout = new Godot.Collections.Dictionary {
			{ "pattern", _pattern == Pattern.PenroseRhombs ? "true Penrose rhombus tiling (P3), every tile edge to edge" : Info.Described },
			{ "pattern_id", Info.Key },
		};
		switch (_pattern) {
			case Pattern.KitesAndDarts:
				layout["kite_long_side_cm"] = Round(_kiteSide, 2);
				layout["kite_short_side_cm"] = Round(_kiteSide / Phi, 2);
				break;
			case Pattern.AmmannBeenker:
				layout["tile_edge_cm"] = Round(_squareEdge, 2);
				break;
			case Pattern.Hats:
				layout["hat_short_side_cm"] = Round(_hatSide, 2);
				layout["hat_long_side_cm"] = Round(_hatSide * Mathf.Sqrt(3.0f), 2);
				break;
			case Pattern.Herringbone:
				layout["plank_width_cm"] = Round(PlankWidth, 2);
				layout["plank_length_cm"] = Round(PlankLength, 2);
				layout["planks_side_by_side"] = _herringboneCourses;
				break;
			case Pattern.Chevron:
				layout["plank_width_cm"] = Round(PlankWidth, 2);
				layout["plank_long_side_cm"] = Round(PlankLength, 2);
				layout["plank_end_cm"] = Round(ChevronEnd, 2);
				layout["end_cut_angle_deg"] = Round(_chevronAngle, 1);
				layout["point_angle_deg"] = Round(2.0f * _chevronAngle, 1);
				break;
			case Pattern.Straight:
				layout["plank_width_cm"] = Round(PlankWidth, 2);
				layout["plank_length_cm"] = Round(PlankLength, 2);
				layout["joint_stagger"] = StaggerKeys[(int)_stagger];
				layout["joint_stagger_note"] = $"Rows run along the pattern's x axis, {JointsText}.";
				break;
			case Pattern.BasketWeave:
				layout["plank_width_cm"] = Round(_basketWidth, 2);
				layout["plank_length_cm"] = Round(BasketLength, 2);
				layout["planks_per_square"] = _basketPlanks;
				layout["square_side_cm"] = Round(BasketLength, 2);
				break;
			case Pattern.Ladder:
				layout["plank_width_cm"] = Round(PlankWidth, 2);
				layout["plank_length_cm"] = Round(PlankLength, 2);
				break;
			case Pattern.Windmill:
				layout["plank_width_cm"] = Round(PlankWidth, 2);
				layout["plank_length_cm"] = Round(PlankLength, 2);
				layout["insert_side_cm"] = Round(InsertSide, 2);
				break;
			default:
				layout["tile_edge_cm"] = Round(_edge, 2);
				break;
		}
		layout["pattern_rotation_deg"] = Round(_rotationDegrees, 1);
		layout["pattern_offset_cm"] = new Godot.Collections.Array { Round(_patternOffset.X, 2), Round(_patternOffset.Y, 2) };
		return layout;
	}

	private Godot.Collections.Dictionary TypeData(int type, TypeTotals totals) {
		float area = TypeArea(type);
		var data = new Godot.Collections.Dictionary {
			{ "id", Info.Ids[type] },
			{ "name", Info.Names[type] },
			{ "material", _materials[type] },
			{ "wood_species", _woods[type].Species.Key },
			{ "color_hex", "#" + _colors[type].ToHtml(false).ToUpperInvariant() },
			{ "shape", Info.Shapes[type] },
		};
		if (_pattern == Pattern.PenroseRhombs) {
			float acute = type == 1 ? 36.0f : 72.0f;
			data["edge_cm"] = Round(_edge, 2);
			data["angles_deg"] = new Godot.Collections.Array { (int)acute, (int)(180.0f - acute) };
			data["height_cm"] = Round(_edge * Mathf.Sin(Mathf.DegToRad(acute)), 2);
			data["long_diagonal_cm"] = Round(2.0f * _edge * Mathf.Cos(Mathf.DegToRad(acute / 2.0f)), 2);
			data["short_diagonal_cm"] = Round(2.0f * _edge * Mathf.Sin(Mathf.DegToRad(acute / 2.0f)), 2);
		}
		else {
			switch (_pattern) {
				case Pattern.Herringbone or Pattern.Straight or Pattern.Ladder:
				case Pattern.Windmill when type == 0:
					data["width_cm"] = Round(PlankWidth, 2);
					data["length_cm"] = Round(PlankLength, 2);
					break;
				case Pattern.Windmill:
					data["width_cm"] = data["length_cm"] = Round(InsertSide, 2);
					break;
				case Pattern.BasketWeave:
					data["width_cm"] = Round(_basketWidth, 2);
					data["length_cm"] = Round(BasketLength, 2);
					break;
				case Pattern.Chevron:
					data["width_cm"] = Round(PlankWidth, 2);
					data["long_side_cm"] = Round(PlankLength, 2);
					data["end_cm"] = Round(ChevronEnd, 2);
					data["end_cut_angle_deg"] = Round(_chevronAngle, 1);
					data["width_note"] = "width_cm is measured square across the long sides; the ends are cut at end_cut_angle_deg to the long sides.";
					break;
			}
			TileGeometry geometry = TypeGeometry(type);
			if (geometry != null) {
				data["sides_cm"] = new Godot.Collections.Array(geometry.Sides.Select(side => Variant.From(Round(side, 2))));
				data["corner_angles_deg"] = new Godot.Collections.Array(geometry.Angles.Select(angle => Variant.From(Round(angle, 1))));
				data["outline_cm"] = PointsData(geometry.Outline, 2);
				data["outline_note"] = "One tile's corners going round, as cut: sides_cm[i] runs from corner i to the next, corner_angles_deg[i] is the angle inside corner i.";
			}
		}
		data["area_cm2"] = Round(area, 1);
		data["whole_tiles"] = totals.Whole;
		data["tiles_to_cut"] = totals.Cut;
		data["tiles_to_buy"] = totals.ToBuy;
		data["small_cuts"] = totals.SmallCuts;
		data["floor_area_covered_m2"] = Round(totals.LaidArea / 10000.0f, 3);
		data["tile_area_bought_m2"] = Round(totals.ToBuy * area / 10000.0f, 3);
		data["offcut_waste_m2"] = Round((totals.ToBuy * area - totals.LaidArea) / 10000.0f, 3);
		return data;
	}

	private Godot.Collections.Array CutPiecesData() {
		var pieces = new Godot.Collections.Array();
		foreach (FloorTile tile in _floor) {
			if (tile.Placement != Placement.Cut)
				continue;
			pieces.Add(new Godot.Collections.Dictionary {
				{ "tile_type", Info.Ids[tile.Type] },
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
				{ "tile_type", Info.Ids[tile.Type] },
				{ "placement", tile.Placement == Placement.Whole ? "whole" : "cut" },
				{ "corners_cm", PointsData(tile.Corners, 1) },
			};
			if (tile.Placement == Placement.Cut)
				data["kept_shape_cm"] = PolygonsData(tile.InsideParts);
			if (_pattern == Pattern.PenroseRhombs)
				data["breaks_matching_rules"] = _ruleBreakers.Contains(tile.BoardId);
			tiles.Add(data);
		}
		return tiles;
	}

	// Which walls a cut piece is cut along: those that one of its sides lies along -
	// on the wall, or on the expansion gap's line in front of it.
	private Godot.Collections.Array WallsTouched(FloorTile tile) {
		const float OnWall = 0.05f;
		int n = _roomOutline.Length;
		var walls = new SortedSet<int>();
		foreach (Vector2[] part in tile.InsideParts) {
			for (int k = 0; k < part.Length; k++) {
				Vector2 p = part[k], q = part[(k + 1) % part.Length];
				if (p.DistanceTo(q) < 2.0f * OnWall)
					continue;
				for (int wall = 0; wall < n; wall++) {
					Vector2 a = _roomOutline[wall], b = _roomOutline[(wall + 1) % n];
					if (AlongWall(p, a, b, OnWall) && AlongWall(q, a, b, OnWall))
						walls.Add(wall);
				}
			}
		}
		return new Godot.Collections.Array(walls.Select(wall => Variant.From(WallName(wall))));
	}

	// Whether a point lies on the line the floor stops at in front of the wall from a
	// to b: the expansion gap from it, within `slack` - the wall itself, with no gap.
	// The line runs on past the wall's ends by the gap, to meet the next wall's line
	// round a corner that juts into the room.
	private bool AlongWall(Vector2 point, Vector2 a, Vector2 b, float slack) {
		if (_wallGap <= 0.0f)
			return PolygonMath.DistanceToSegment(point, a, b) < slack;
		float length = a.DistanceTo(b);
		if (length < slack)
			return false;
		Vector2 along = (b - a) / length;
		float at = (point - a).Dot(along);
		float off = Mathf.Abs(along.Cross(point - a));
		return at > -_wallGap - slack && at < length + _wallGap + slack && Mathf.Abs(off - _wallGap) < slack;
	}

	private static Godot.Collections.Array PolygonsData(Vector2[][] polygons) =>
		new Godot.Collections.Array(polygons.Select(polygon => Variant.From(PointsData(polygon, 1))));

	private static Godot.Collections.Array PointsData(Vector2[] points, int digits) =>
		new Godot.Collections.Array(points.Select(p => Variant.From(PointData(p, digits))));

	private static Godot.Collections.Array PointData(Vector2 p, int digits) =>
		new Godot.Collections.Array { Round(p.X, digits), Round(p.Y, digits) };

	private string ShoppingMarkdown(Godot.Collections.Dictionary data) {
		TypeTotals[] totals = AllTotals();
		string Text(FormattableString text) => FormattableString.Invariant(text);
		string TypeName(int type) => $"{Info.Names[type]} ({_materials[type]})";
		string Color(int type) => "#" + _colors[type].ToHtml(false).ToUpperInvariant();
		Vector2[] corners = RoomCorners;
		Rect2 bounds = BoundsOf(corners);
		float floorArea = Mathf.Abs(PolygonMath.SignedArea(corners));
		var md = new StringBuilder();
		md.AppendLine(_pattern == Pattern.PenroseRhombs ? "# Penrose floor - plan and shopping data" : $"# Floor plan and shopping data - {Info.Name}");
		md.AppendLine();
		md.AppendLine(Text($"Exported from the Room Planner (Squidy Defence) on {DateTime.Now:yyyy-MM-dd HH:mm}. Lengths in cm, areas in m² unless marked cm², angles in degrees."));
		md.AppendLine();
		md.AppendLine("## Room");
		md.AppendLine();
		if (IsDrawn)
			md.AppendLine(Text($"- An outline of {corners.Length} straight walls, floor area {floorArea / 10000.0f:0.00} m², {Perimeter / 100.0f:0.00} m of wall all round, inside a {bounds.Size.X:0.#} × {bounds.Size.Y:0.#} cm box."));
		else
			md.AppendLine(Text($"- {_roomWidth:0.#} × {_roomDepth:0.#} cm, floor area {floorArea / 10000.0f:0.00} m²."));
		if (_wallGap > 0.0f)
			md.AppendLine(Text($"- The floor stops {_wallGap:0.0#} cm short of the walls - an expansion gap, under the skirting - so {_layArea / 10000.0f:0.00} m² of it is laid."));
		md.AppendLine(_pattern switch {
			Pattern.KitesAndDarts => Text($"- Tiled with a Penrose kite and dart tiling (P2): kites and darts with {_kiteSide:0.##} cm long sides and {_kiteSide / Phi:0.##} cm short sides, laid edge to edge."),
			Pattern.AmmannBeenker => Text($"- Tiled with an Ammann-Beenker tiling: squares and 45° rhombi with {_squareEdge:0.##} cm sides, laid edge to edge."),
			Pattern.Hats => Text($"- Tiled with the \"hat\" aperiodic monotile: 13-sided hats and mirrored hats, with sides of {_hatSide:0.##}, {_hatSide * Mathf.Sqrt(3.0f):0.##} and {2.0f * _hatSide:0.##} cm."),
			Pattern.Herringbone => Text($"- Laid in herringbone: {PlankWidth:0.##} × {PlankLength:0.##} cm planks, A and B, each at right angles to the ones it meets end on")
				+ (_herringboneCourses > 1 ? Text($", {_herringboneCourses} side by side ({(_herringboneCourses == 2 ? "double" : "triple")} herringbone).") : "."),
			Pattern.Chevron => Text($"- Laid in chevron (French herringbone): parallelogram planks {PlankWidth:0.##} cm wide with {PlankLength:0.##} cm long sides, their ends cut at {_chevronAngle:0}° - A planks and their mirror image, B planks - meeting in {2.0f * _chevronAngle:0}° points."),
			Pattern.Straight => Text($"- Laid straight: {PlankWidth:0.##} × {PlankLength:0.##} cm planks end to end in rows, {JointsText}."),
			Pattern.BasketWeave => Text($"- Laid in basket weave: {_basketWidth:0.##} × {BasketLength:0.##} cm planks, {_basketPlanks} side by side to each {BasketLength:0.##} cm square, running one way (A planks) and the other (B planks) in turn."),
			Pattern.Ladder => Text($"- Laid as a ladder: {PlankWidth:0.##} × {PlankLength:0.##} cm planks, the rails end to end in rows and the rungs side by side across between them."),
			Pattern.Windmill => HasNoInserts
				? Text($"- Laid as a windmill: {PlankWidth:0.##} cm square planks, four to a square of the grid - no inserts.")
				: Text($"- Laid as a windmill: four {PlankWidth:0.##} × {PlankLength:0.##} cm planks round each {InsertSide:0.##} cm square insert, making {PlankWidth + PlankLength:0.##} cm squares laid in a grid."),
			_ => Text($"- Tiled with a true Penrose rhombus tiling (P3): two rhombus tile types with {_edge:0.#} cm edges, laid edge to edge."),
		});
		if (IsDrawn) {
			md.AppendLine();
			md.AppendLine("| Wall | From (x, y) | To (x, y) | Length |");
			md.AppendLine("|---|---|---|---|");
			for (int i = 0; i < corners.Length; i++) {
				Vector2 from = corners[i], to = corners[(i + 1) % corners.Length];
				md.AppendLine(Text($"| {WallName(i)} | {from.X:0.#}, {from.Y:0.#} | {to.X:0.#}, {to.Y:0.#} | {from.DistanceTo(to):0.#} cm |"));
			}
		}
		md.AppendLine();
		md.AppendLine("## Tile types");
		md.AppendLine();
		if (_pattern == Pattern.PenroseRhombs) {
			md.AppendLine("| Tile | Material | Color | Angles | Height | Diagonals (long × short) | Area each |");
			md.AppendLine("|---|---|---|---|---|---|---|");
			for (int type = 0; type < 2; type++) {
				float acute = type == 1 ? 36.0f : 72.0f;
				float height = _edge * Mathf.Sin(Mathf.DegToRad(acute));
				float longDiagonal = 2.0f * _edge * Mathf.Cos(Mathf.DegToRad(acute / 2.0f));
				float shortDiagonal = 2.0f * _edge * Mathf.Sin(Mathf.DegToRad(acute / 2.0f));
				md.AppendLine(Text($"| {Info.Names[type]} | {_materials[type]} | {Color(type)} | {acute:0}° / {180.0f - acute:0}° | {height:0.00} cm | {longDiagonal:0.00} × {shortDiagonal:0.00} cm | {TypeArea(type):0.0} cm² |"));
			}
		}
		else {
			md.AppendLine("| Tile | Material | Color | Shape | Sides, going round | Corner angles, going round | Area each |");
			md.AppendLine("|---|---|---|---|---|---|---|");
			for (int type = 0; type < TypeCount; type++) {
				TileGeometry geometry = TypeGeometry(type);
				string sides = geometry == null ? "-" : string.Join(", ", geometry.Sides.Select(side => side.ToString("0.##", CultureInfo.InvariantCulture))) + " cm";
				string angles = geometry == null ? "-" : string.Join(", ", geometry.Angles.Select(angle => angle.ToString("0.#", CultureInfo.InvariantCulture) + "°"));
				md.AppendLine(Text($"| {Info.Names[type]} | {_materials[type]} | {Color(type)} | {Info.Shapes[type]} | {sides} | {angles} | {TypeArea(type):0.0} cm² |"));
			}
			md.AppendLine();
			md.AppendLine("Each tile type's exact outline is `outline_cm` in its `tile_types` entry in the data below.");
		}
		md.AppendLine();
		md.AppendLine("## Quantities");
		md.AppendLine();
		md.AppendLine("| Tile | Whole tiles | Tiles to cut | Tiles to buy | Floor covered | Tile area bought | Off-cut waste | Small cuts |");
		md.AppendLine("|---|---|---|---|---|---|---|---|");
		for (int type = 0; type < totals.Length; type++) {
			TypeTotals t = totals[type];
			float bought = t.ToBuy * TypeArea(type);
			md.AppendLine(Text($"| {TypeName(type)} | {t.Whole} | {t.Cut} | **{t.ToBuy}** | {t.LaidArea / 10000.0f:0.00} m² | {bought / 10000.0f:0.00} m² | {(bought - t.LaidArea) / 10000.0f:0.00} m² | {t.SmallCuts} |"));
		}
		if (totals.Length > 1) {
			float allBought = BoughtArea(totals);
			float allLaid = totals.Sum(t => t.LaidArea);
			md.AppendLine(Text($"| All | {totals.Sum(t => t.Whole)} | {totals.Sum(t => t.Cut)} | **{totals.Sum(t => t.ToBuy)}** | {allLaid / 10000.0f:0.00} m² | {allBought / 10000.0f:0.00} m² | {(allBought - allLaid) / 10000.0f:0.00} m² | {totals.Sum(t => t.SmallCuts)} |"));
		}
		md.AppendLine();
		md.AppendLine("## Skirting");
		md.AppendLine();
		(float walls, float skirting, int boards) = Skirting();
		(int inside, int outside) = SkirtingCorners();
		string doorways = _doorways > 0.0f ? Text($", less {Mathf.Min(_doorways, walls) / 100.0f:0.00} m of doorways") : ", no doorways entered";
		md.AppendLine(Text($"- {skirting / 100.0f:0.00} m of skirting: {walls / 100.0f:0.00} m of wall{doorways}."));
		md.AppendLine(Text($"- **{boards}** boards of {_boardLength:0.#} cm, with {SkirtingAllowance * 100.0f:0}% added for the cuts."));
		md.AppendLine(Text($"- {inside} inside corner{(inside == 1 ? "" : "s")} and {outside} outside corner{(outside == 1 ? "" : "s")} (jutting into the room), each a mitre cut or a corner piece."));
		md.AppendLine();
		md.AppendLine("## Assumptions");
		md.AppendLine();
		foreach (string assumption in Assumptions())
			md.AppendLine($"- {assumption}");
		md.AppendLine();
		md.AppendLine("## Cut pieces");
		md.AppendLine();
		string frame = IsDrawn
			? "corners in cm in the same frame as the walls above (x to the right, y down as drawn)"
			: Text($"corners in cm from the room's top-left corner as drawn, x along the {_roomWidth:0.#} cm width and y along the {_roomDepth:0.#} cm depth");
		md.AppendLine(Text($"{totals.Sum(t => t.Cut)} tiles have to be cut to fit along the walls. Each is listed in `cut_pieces` in the data below: its tile type, how much of it stays on the floor, which walls it is cut along, and the shape that stays - {frame}."));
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

	// Takes on a plan as WriteState writes it. Anything missing keeps its value - but
	// what plans from before there was a choice don't have is as it was then: Penrose
	// rhombi in a rectangle, single herringbone, oak and walnut, no expansion gap, and
	// no doorways in skirting of the usual boards.
	private void ReadState(ConfigFile config) {
		string kind = (string)config.GetValue("pattern", "kind", Patterns[Pattern.PenroseRhombs].Key);
		_pattern = Patterns.Where(entry => entry.Value.Key == kind).Select(entry => entry.Key).DefaultIfEmpty(Pattern.PenroseRhombs).First();
		_edge = (float)config.GetValue("room", "edge", _edge);
		_kiteSide = (float)config.GetValue("pattern", "kite_long_side", _kiteSide);
		_squareEdge = (float)config.GetValue("pattern", "ammann_beenker_edge", _squareEdge);
		_hatSide = (float)config.GetValue("pattern", "hat_short_side", _hatSide);
		_plankWidth = (float)config.GetValue("pattern", "plank_width", _plankWidth);
		_plankLength = (float)config.GetValue("pattern", "plank_length", _plankLength);
		_herringboneCourses = Math.Clamp((int)config.GetValue("pattern", "herringbone_side_by_side", 1), 1, MaxCourses);
		float angle = (float)config.GetValue("pattern", "chevron_cut_angle", _chevronAngle);
		_chevronAngle = ChevronAngles.OrderBy(choice => Mathf.Abs(choice - angle)).First();
		int stagger = Array.IndexOf(StaggerKeys, (string)config.GetValue("pattern", "straight_stagger", StaggerKeys[(int)_stagger]));
		_stagger = stagger >= 0 ? (Stagger)stagger : Stagger.Wild;
		_basketWidth = (float)config.GetValue("pattern", "basket_plank_width", _basketWidth);
		_basketPlanks = Math.Clamp((int)config.GetValue("pattern", "basket_planks", _basketPlanks), MinBasketPlanks, MaxBasketPlanks);
		_roomShape =(string)config.GetValue("room", "shape", "rectangle") == "drawn" ? RoomShape.Drawn : RoomShape.Rectangle;
		_roomWidth = (float)config.GetValue("room", "width", _roomWidth);
		_roomDepth = (float)config.GetValue("room", "depth", _roomDepth);
		_drawnCorners = config.GetValue("room", "corners", Array.Empty<Vector2>()).AsVector2Array();
		if (_drawnCorners.Length > 0 && !IsProperOutline(_drawnCorners))
			_drawnCorners = Array.Empty<Vector2>();
		_drawnAnchor = (Vector2)config.GetValue("room", "anchor", _drawnCorners.Length > 0 ? BoundsOf(_drawnCorners).GetCenter() : Vector2.Zero);
		_padding = (float)config.GetValue("room", "padding", _padding);
		_wallGap = Mathf.Clamp((float)config.GetValue("room", "expansion_gap", 0.0f), 0.0f, MaxWallGap);
		_doorways = Mathf.Max(0.0f, (float)config.GetValue("skirting", "doorways", 0.0f));
		_boardLength = Mathf.Clamp((float)config.GetValue("skirting", "board_length", DefaultBoardLength), 30.0f, 600.0f);
		_rotationDegrees = (float)config.GetValue("pattern", "rotation", _rotationDegrees);
		_patternOffset = (Vector2)config.GetValue("pattern", "offset", _patternOffset);
		// Type 0 and 1 keep the names they had when there were only thick and thin.
		_colors[0] = (Color)config.GetValue("colors", "thick", _colors[0]);
		_colors[1] = (Color)config.GetValue("colors", "thin", _colors[1]);
		_materials[0] = (string)config.GetValue("materials", "thick", _materials[0]);
		_materials[1] = (string)config.GetValue("materials", "thin", _materials[1]);
		_woods[0].Species = WoodNamed((string)config.GetValue("wood", "thick", StartingWoods[0]), 0);
		_woods[1].Species = WoodNamed((string)config.GetValue("wood", "thin", StartingWoods[1]), 1);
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
		config.SetValue("room", "expansion_gap", _wallGap);
		config.SetValue("room", "shape", _roomShape == RoomShape.Drawn ? "drawn" : "rectangle");
		config.SetValue("room", "corners", _drawnCorners);
		config.SetValue("room", "anchor", _drawnAnchor);
		config.SetValue("pattern", "kind", Info.Key);
		config.SetValue("pattern", "rotation", _rotationDegrees);
		config.SetValue("pattern", "offset", _patternOffset);
		config.SetValue("pattern", "kite_long_side", _kiteSide);
		config.SetValue("pattern", "ammann_beenker_edge", _squareEdge);
		config.SetValue("pattern", "hat_short_side", _hatSide);
		config.SetValue("pattern", "plank_width", _plankWidth);
		config.SetValue("pattern", "plank_length", _plankLength);
		config.SetValue("pattern", "herringbone_side_by_side", _herringboneCourses);
		config.SetValue("pattern", "chevron_cut_angle", _chevronAngle);
		config.SetValue("pattern", "straight_stagger", StaggerKeys[(int)_stagger]);
		config.SetValue("pattern", "basket_plank_width", _basketWidth);
		config.SetValue("pattern", "basket_planks", _basketPlanks);
		config.SetValue("colors", "thick", _colors[0]);
		config.SetValue("colors", "thin", _colors[1]);
		config.SetValue("materials", "thick", _materials[0]);
		config.SetValue("materials", "thin", _materials[1]);
		config.SetValue("rules", "show", _showRules);
		config.SetValue("wood", "show", _showWood);
		config.SetValue("wood", "grain_along", _grain == Grain.Sides ? "sides" : "long_diagonal");
		config.SetValue("wood", "thick", _woods[0].Species.Key);
		config.SetValue("wood", "thin", _woods[1].Species.Key);
		config.SetValue("skirting", "doorways", _doorways);
		config.SetValue("skirting", "board_length", _boardLength);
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
		ForgetSearch();
		_layoutName = name;
		float zoom = Mathf.Clamp((float)config.GetValue("view", "zoom", _camera.Zoom.X), MinZoom, MaxZoom);
		_camera.Zoom = new Vector2(zoom, zoom);
		_camera.Position = (Vector2)config.GetValue("view", "position", _camera.Position);
		_dirty = true;
		UpdateRoomGeometry();
		// Every field shows the layout's values when the panel is made afresh.
		RebuildPanel();
		SetRoomTool(RoomTool.None);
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
	// isn't one, as when the planner's still on the plan it kept from last time. A
	// setting the saved layout doesn't have (it's older than the setting) counts as
	// what loading it would leave (see ReadState).
	private bool IsUnsaved() {
		var saved = new ConfigFile();
		if (_layoutName == "" || saved.Load(LayoutPath(_layoutName)) != Error.Ok)
			return true;
		var current = new ConfigFile();
		WriteState(current);
		foreach (string section in current.GetSections()) {
			foreach (string key in current.GetSectionKeys(section)) {
				Variant mine = current.GetValue(section, key);
				Variant theirs = saved.HasSectionKey(section, key) ? saved.GetValue(section, key) : (section, key) switch {
					("pattern", "kind") => (Variant)Patterns[Pattern.PenroseRhombs].Key,
					("room", "shape") => (Variant)"rectangle",
					("room", "corners") => (Variant)Array.Empty<Vector2>(),
					("room", "anchor") => (Variant)Vector2.Zero,
					("pattern", "herringbone_side_by_side") => (Variant)1,
					("room", "expansion_gap") => (Variant)0.0f,
					("wood", "thick") => (Variant)StartingWoods[0],
					("wood", "thin") => (Variant)StartingWoods[1],
					("skirting", "doorways") => (Variant)0.0f,
					("skirting", "board_length") => (Variant)DefaultBoardLength,
					_ => mine,
				};
				if (GD.VarToStr(mine) != GD.VarToStr(theirs))
					return true;
			}
		}
		return false;
	}

	private void Confirm(string question, string action, Action confirmed) {
		_confirm.DialogText = question;
		_confirm.OkButtonText = action;
		_confirmed = confirmed;
		_confirm.PopupCentered();
	}
}
