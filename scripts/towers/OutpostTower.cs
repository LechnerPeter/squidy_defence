using Godot;
using System.Collections.Generic;

public partial class OutpostTower : BaseTower {
	// Hat boards: the platforms a tower has taken over, and the walls (CellShapes
	// indices) that came with them - see hand_over_walls.
	private readonly HashSet<int> _handedOverPlatforms = new HashSet<int>();
	private readonly HashSet<int> _handedOverWalls = new HashSet<int>();

	public OutpostTower() {
		tower_type = "outpost";
	}

	protected override int BaseTier => 2;
	protected override string BaseTowerName => "Outpost";
	protected override int BaseCost => 25;
	protected override int BaseCostStep => 5;
	protected override string BaseFlavor => GameData.CurrentTiling == TilingKind.Hat
		? "3 walls fused where they meet at one junction — build one tower on them and it takes over the whole outpost, stronger behind cover."
		: "3 walls fused where they meet at one junction, with a raised platform at its center — build one tower there, stronger behind cover.";
	protected override string BaseAbbreviation => "OUT";
	protected override bool HasPlinth => false;

	// Hat boards: a tower built on one of this outpost's platforms has taken over
	// these walls (see BaseTower.PlaceOutpostTakeover), so the outpost stops drawing
	// anything of its own there - their tiles, the platform's ring and the tile-buff
	// rings - since rings drawn here would otherwise land on top of that tower's
	// walls. Its glyph goes too: it sits where all its walls meet, so it would lie
	// half across the tower's. Once every wall is handed over (always, for a small
	// outpost) there's nothing of the outpost left to show at all.
	public void hand_over_walls(int platformIndex, int[] wallShapes) {
		_handedOverPlatforms.Add(platformIndex);
		HideGlyph();
		foreach (int wall in wallShapes) {
			_handedOverWalls.Add(wall);
			HideBody(wall);
		}
		if (_handedOverWalls.Count >= CellShapes.Count)
			Visible = false;
		QueueRedraw();
	}

	protected override bool ShowsTileBuffsAt(int shapeIndex) => !_handedOverWalls.Contains(shapeIndex);

	protected override void OnVisualsRebuilt() {
		foreach (int wall in _handedOverWalls)
			HideBody(wall);
		if (_handedOverPlatforms.Count > 0)
			HideGlyph();
	}

	public override void _Draw() {
		for (int i = 0; i < platform_offsets.Count; i++) {
			if (!_handedOverPlatforms.Contains(i))
				DrawArc((Vector2)platform_offsets[i], CellSize * 0.4f, 0.0f, Mathf.Tau, 20, new Color(1.0f, 0.85f, 0.3f, 0.75f), 2.0f);
		}
		DrawTileBuffIcon();
	}
}
