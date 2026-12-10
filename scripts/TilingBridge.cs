using Godot;
using System.Linq;
using Tilings;

// Glue between the Godot-free tiling packages and the game. The packages use
// System.Numerics.Vector2; the game keeps Godot.Vector2 for everything it draws.
//
// Goes in: scripts/TilingBridge.cs of the game. Call TilingBridge.Init() once at
// start-up (GameManager._Ready, before any board is generated).
public static class TilingBridge {
	// Sends the packages' warnings where GD.PushWarning used to send them, and keeps
	// the old "only in debug builds" behaviour of the two warnings that had it.
	public static void Init() {
		TilingLog.Warning = message => GD.PushWarning(message);
		TilingLog.DebugWarnings = OS.IsDebugBuild();
	}

	public static Vector2 ToGodot(this System.Numerics.Vector2 v) => new Vector2(v.X, v.Y);
	public static System.Numerics.Vector2 ToNumerics(this Vector2 v) => new System.Numerics.Vector2(v.X, v.Y);
	public static Vector2[] ToGodot(this System.Numerics.Vector2[] v) => v.Select(p => new Vector2(p.X, p.Y)).ToArray();
	public static System.Numerics.Vector2[] ToNumerics(this Vector2[] v) => v.Select(p => new System.Numerics.Vector2(p.X, p.Y)).ToArray();
}
