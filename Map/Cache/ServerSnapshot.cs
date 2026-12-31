namespace CalamityFullMap.Map
{
	/// <summary>
	/// One chunk's worth of server-side tile fields, produced on the server thread
	/// (Phase 5 server-assisted reveal) and colourised/applied on the client main
	/// thread. Fields (not colours) are transported because the map palette is never
	/// built on a dedicated server — colour computation happens on the client via
	/// FieldTileColorizer. `Sequence` is a per-client, per-chunk version number from
	/// the server: a snapshot is only applied if newer than the one already shown.
	/// </summary>
	internal sealed class ServerChunkSnapshot
	{
		public int ChunkTileX;
		public int ChunkTileY;
		public int Width;
		public int Height;
		public long Sequence;
		public float SolidFraction;
		public ulong FieldsChecksum; // hash of Tiles, comparable to the client's tile checksum
		public TileField[] Tiles; // row-major, length Width * Height
	}
}
