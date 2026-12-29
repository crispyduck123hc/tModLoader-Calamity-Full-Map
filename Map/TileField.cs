namespace CalamityFullMap.Map
{
	/// <summary>
	/// The colour-determining fields of one tile, as copied from the server's
	/// authoritative tile array (Phase 5). This is the transport payload: fields are
	/// stable ids/values shared by all peers, unlike palette indices (whose modded
	/// section is built only on clients — see FieldTileColorizer).
	/// </summary>
	internal struct TileField
	{
		public ushort Type;
		public ushort Wall;
		public short FrameX;
		public short FrameY;
		public byte Paint;
		public byte WallPaint;
		public byte LiquidAmount;
		public byte LiquidType;
		public bool TileInvisible;
		public bool WallInvisible;
		// Tile type 0 is dirt, not "none" - a tile is present iff HasTile, regardless of Type.
		public bool HasTile;

		public bool EqualsFields(TileField other)
		{
			return Type == other.Type && Wall == other.Wall
				&& FrameX == other.FrameX && FrameY == other.FrameY
				&& Paint == other.Paint && WallPaint == other.WallPaint
				&& LiquidAmount == other.LiquidAmount && LiquidType == other.LiquidType
				&& TileInvisible == other.TileInvisible && WallInvisible == other.WallInvisible && HasTile == other.HasTile;
		}

		public static TileField FromTile(Terraria.Tile tile)
		{
			return new TileField
			{
				Type = tile.TileType,
				Wall = tile.WallType,
				FrameX = tile.TileFrameX,
				FrameY = tile.TileFrameY,
				Paint = tile.TileColor,
				WallPaint = tile.WallColor,
				LiquidAmount = tile.LiquidAmount,
				LiquidType = (byte)tile.LiquidType,
				TileInvisible = tile.IsTileInvisible,
				WallInvisible = tile.IsWallInvisible,
				HasTile = tile.HasTile,
			};
		}
	}
}
