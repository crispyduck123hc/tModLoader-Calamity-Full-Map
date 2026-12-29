using System;
using System.Reflection;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Map;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Client-side colouriser for server-sent tile fields (Phase 5).
	///
	/// The dedicated server never builds the map palette (`MapHelper.Initialize` and
	/// mod map-entry setup both skip when `dedServ`, so `colorLookup` is null there
	/// and `TileColorResolver`/`MapHelper.CreateMapTile` throw on the server). So the
	/// server sends raw tile fields (see <see cref="TileField"/>) and colourisation
	/// happens here, on the client, where the palette exists.
	///
	/// This replicates the colour-relevant core of `MapHelper.CreateMapTile` from
	/// fields instead of `Main.tile`: active tile → `tileLookup` entry + variant +
	/// paint; else wall → `wallLookup` entry + wall paint; else liquid → liquid slot;
	/// else by-depth empty slots (sky gradient / dirt / rock / hell), expanded with
	/// `GetMapTileXnaColor`. Variant selection calls the game's own
	/// `GetTileBaseOption` with this client's tile at the coordinates as the cache —
	/// for frame-dependent furniture variants that tile is the unsynced/empty one, so
	/// those variants may differ from the server's choice; terrain (the vast majority
	/// of tiles) does not depend on the cache tile and matches.
	///
	/// Deliberate simplifications vs `CreateMapTile`: no snow-neighbourhood sampling
	/// for underground empty tiles (dirt/rock gradient index 0), no remix sky
	/// special case. Palette range offsets are private fields in this game version,
	/// read once via reflection (the client palette is always initialized).
	/// </summary>
	internal static class FieldTileColorizer
	{
		private static bool _positionsInitialized;
		private static ushort _liquidPosition;
		private static ushort _skyPosition;
		private static ushort _dirtPosition;
		private static ushort _rockPosition;
		private static ushort _hellPosition;

		public static Color Resolve(int tileX, int tileY, TileField field)
		{
			EnsurePositionsInitialized();

			ushort entry = 0;
			byte paint = 0;

			if (field.HasTile && !field.TileInvisible)
			{
				if (MapHelper.tileLookup != null && field.Type < MapHelper.tileLookup.Length && MapHelper.tileLookup[field.Type] != 0)
				{
					int variant = 0;
					MapHelper.GetTileBaseOption(tileX, tileY, field.Type, Main.tile[tileX, tileY], ref variant);
					entry = (ushort)(MapHelper.tileLookup[field.Type] + variant);
					paint = field.Type == 160 ? (byte)0 : field.Paint;
				}
			}
			else if (field.Wall != WallID.None && !field.WallInvisible
				&& MapHelper.wallLookup != null && field.Wall < MapHelper.wallLookup.Length && MapHelper.wallLookup[field.Wall] != 0)
			{
				entry = MapHelper.wallLookup[field.Wall];
				paint = IsUnpaintedWall(field.Wall) ? (byte)0 : field.WallPaint;
			}
			else if (field.LiquidAmount > 32)
			{
				entry = (ushort)(_liquidPosition + field.LiquidType);
			}
			else if (tileY < Main.worldSurface)
			{
				int gradient = (byte)(255.0 * (tileY / Main.worldSurface));
				entry = (ushort)(_skyPosition + gradient);
			}
			else if (tileY < Main.UnderworldLayer)
			{
				entry = tileY < Main.rockLayer ? _dirtPosition : _rockPosition;
			}
			else
			{
				entry = _hellPosition;
			}

			MapTile mapTile = MapTile.Create(entry, byte.MaxValue, paint);
			Color color = MapHelper.GetMapTileXnaColor(ref mapTile);
			return new Color(color.R, color.G, color.B, 255);
		}

		private static bool IsUnpaintedWall(ushort wallType)
		{
			// Mirrors the wall cases in MapHelper.CreateMapTile that ignore wall paint.
			return wallType == 21 || wallType == 88 || wallType == 93 || wallType == 168 || wallType == 241;
		}

		private static void EnsurePositionsInitialized()
		{
			if (_positionsInitialized)
			{
				return;
			}

			_positionsInitialized = true;

			try
			{
				Type mapHelperType = typeof(MapHelper);
				_liquidPosition = ReadPalettePosition(mapHelperType, "liquidPosition");
				_skyPosition = ReadPalettePosition(mapHelperType, "skyPosition");
				_dirtPosition = ReadPalettePosition(mapHelperType, "dirtPosition");
				_rockPosition = ReadPalettePosition(mapHelperType, "rockPosition");
				_hellPosition = ReadPalettePosition(mapHelperType, "hellPosition");
			}
			catch
			{
				// Leave all positions at 0: affected categories fall back to entry 0.
			}
		}

		private static ushort ReadPalettePosition(Type mapHelperType, string fieldName)
		{
			FieldInfo field = mapHelperType.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Static);
			return field?.GetValue(null) is ushort value ? value : (ushort)0;
		}
	}
}
