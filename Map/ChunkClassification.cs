namespace CalamityFullMap.Map
{
	/// <summary>
	/// Pure classification helpers for chunks rendered from this client's tiles.
	/// Kept free of Terraria types so the rules can be unit-tested outside the game
	/// (see the automated test harness used during development).
	/// </summary>
	internal static class ChunkClassification
	{
		/// <summary>
		/// <summary>
		/// Heuristic: a chunk rendered from client tiles whose solid-tile share
		/// is below 50% is treated as "not (fully) synced yet" and is eligible to
		/// be replaced/requested from the server, **regardless of depth**. Depth
		/// must not be part of the test: surface-straddling chunks, ocean chunks
		/// and floating islands above the surface all break surface-relative
		/// rules, and a partially synced surface chunk sits at only ~20% solid
		/// (its underground part synced, its surface part not) - any threshold
		/// below that misclassifies it as complete. Requesting a legitimately
		/// sparse chunk is harmless (the server sends back the same data), while
		/// missing a real unsynced part is a visible hole - so the threshold
		/// errs toward requesting. Only chunks at least half solid - the
		/// signature of a fully synced underground chunk - are protected as
		/// ClientLive; promotion back to client rendering additionally requires
		/// the client density to catch up to the snapshot's (see ChecksumTracker).
		/// </summary>
		public static bool IsLikelyUnsynced(float hasTileFraction)
		{
			return hasTileFraction < 0.50f;
		}
	}
}
