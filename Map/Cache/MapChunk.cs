using Microsoft.Xna.Framework.Graphics;

namespace CalamityFullMap.Map
{
	/// <summary>Where a chunk's current texture came from (Phase 5 server-assisted reveal merging). See ServerSnapshotInbox.cs for the merge rules.</summary>
	internal enum MapChunkSource
	{
		/// <summary>Never rendered, or invalidated and waiting to re-render from client tiles.</summary>
		Unknown,
		/// <summary>Rendered from this client's real (synced) tiles. Live data always wins over server snapshots.</summary>
		ClientLive,
		/// <summary>Rendered from this client's tiles which were (almost) empty - section not yet synced. A server snapshot may replace it.</summary>
		EmptyClient,
		/// <summary>Rendered from a server-sent snapshot. Replaced only by a newer snapshot, or by promotion to ClientLive once real client tiles arrive.</summary>
		ServerSnapshot,
	}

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
		public MapChunkSource Source;
		public long ServerSequence; // newest server snapshot sequence applied to this chunk
	}
}
