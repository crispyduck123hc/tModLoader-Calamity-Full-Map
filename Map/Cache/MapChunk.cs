using Microsoft.Xna.Framework.Graphics;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// One 256×256-tile block of the world (edge blocks may be smaller) and its
	/// rendered image. Plain state holder owned by <see cref="WorldMapCache"/>'s
	/// chunk array — logic lives in the partial-class files under Map/Cache/.
	/// </summary>
	internal sealed class MapChunk
	{
		public int TileX;
		public int TileY;
		public int WidthTiles;
		public int HeightTiles;
		public Texture2D Texture;
		public ulong Checksum;
		public float HasTileFraction; // diagnostic: share of tiles with a solid tile at render time
		public long RenderedTimestamp;
		public long LastInvalidatedTimestamp;
		public long QuarantinedUntilTimestamp;
		public bool RenderFailed;
		public long RetryAfterTimestamp;
	}
}
