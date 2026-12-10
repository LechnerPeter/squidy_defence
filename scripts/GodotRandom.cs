using Godot;
using System;

// The tiling packages take a System.Random wherever the old code called GD.Randf (only
// HatTiling.Generate does). This one draws from Godot's own generator, so a seeded
// GD.Seed still makes the board reproducible, as before. Only NextSingle is used by
// the packages; the others are filled in so it is a well-behaved Random anyway.
//
// Goes in: scripts/GodotRandom.cs of the game. Used as
//   HatTiling.Generate(hatUnit, radius, GodotRandom.Instance)
public sealed class GodotRandom : Random {
	public static readonly GodotRandom Instance = new GodotRandom();

	public override float NextSingle() => GD.Randf();
	public override double NextDouble() => GD.Randf();
	public override int Next() => (int)(GD.Randi() & 0x7FFFFFFF);
	public override int Next(int maxValue) => maxValue <= 0 ? 0 : (int)(GD.Randi() % (uint)maxValue);
	public override int Next(int minValue, int maxValue) => minValue + Next(maxValue - minValue);
}
