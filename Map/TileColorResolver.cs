using Microsoft.Xna.Framework;
using Terraria;
using Terraria.Map;
using CalamityFullMap.Compat;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Decides the colour of one world tile for the rendered map, in priority order:
	///
	/// 1. Explored tiles: the game's stored map record (<c>Main.Map[x, y]</c>), which
	///    already contains the colour the engine computed for that tile — including
	///    colours registered by whatever mod owns the tile. Light is forced to full
	///    so explored and unexplored areas have the same brightness.
	/// 2. Unexplored tiles: <see cref="MapHelper.CreateMapTile(int, int, byte)"/>
	///    computes that same engine colour directly from the real tile in
	///    <c>Main.tile[x, y]</c> (tile, wall, liquid, paint) **without** storing it in
	///    the explored record — so the built-in map still only shows explored areas,
	///    and nothing about the world is changed or synced. This is what makes the
	///    full reveal work for vanilla, Calamity, and Infernum tiles alike.
	/// 3. Compatibility override: <see cref="CompatLayer.TryOverrideColor"/> gets the
	///    last word for any tile the engine still colours wrongly (Phase 3).
	///
	/// This class only reads state; it never writes tiles or map records.
	/// </summary>
	public class TileColorResolver
	{
		private readonly CompatLayer _compatLayer;

		public TileColorResolver(CompatLayer compatLayer)
		{
			_compatLayer = compatLayer;
		}

		public Color Resolve(int tileX, int tileY)
		{
			Color engineColor = ResolveEngineColor(tileX, tileY);

			if (_compatLayer.TryOverrideColor(tileX, tileY, out Color overrideColor))
			{
				return MakeOpaque(overrideColor);
			}

			return engineColor;
		}

		private static Color ResolveEngineColor(int tileX, int tileY)
		{
			if (Main.Map.IsRevealed(tileX, tileY))
			{
				MapTile revealedTile = Main.Map[tileX, tileY];
				revealedTile.Light = byte.MaxValue;
				return MakeOpaque(MapHelper.GetMapTileXnaColor(ref revealedTile));
			}

			MapTile unexploredTile = MapHelper.CreateMapTile(tileX, tileY, byte.MaxValue);
			return MakeOpaque(MapHelper.GetMapTileXnaColor(ref unexploredTile));
		}

		private static Color MakeOpaque(Color color)
		{
			// Chunk textures are fully opaque, and empty-air colours can carry alpha 0.
			return new Color(color.R, color.G, color.B, 255);
		}
	}
}
