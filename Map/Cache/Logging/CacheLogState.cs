namespace CalamityFullMap.Map
{
	/// <summary>
	/// Diagnostic-only state for <see cref="WorldMapCache"/>: counters and timestamps
	/// used solely by the logging in CacheDiagnostics.cs (open/close lines, 5-second
	/// heartbeat, one-time completion line, invalidation counts) and incremented at
	/// the relevant moments in the renderer/checksum tracker. Nothing here affects
	/// rendering behaviour — deleting this class and its increments would only lose
	/// log detail. It exists to distinguish the possible causes of visible flicker
	/// from the log alone: pop-in of never-rendered chunks, background invalidation,
	/// or (should be impossible now) invalidation while the map is open.
	///
	/// Not held here, deliberately: `_mainThreadId`/`_pendingInvalidate` (Cache/
	/// ThreadContext.cs) look similar but are functional, not diagnostic — they gate
	/// texture creation/disposal to the main thread. Likewise `_renderedCount`,
	/// `_checksumCursor` and `_checkBudgetThisUpdate` in the core file drive actual
	/// rendering/checksum work and stay there.
	/// </summary>
	internal sealed class CacheLogState
	{
		// Completion-line state (logged once per world, in CacheDiagnostics).
		internal long BuildStartTimestamp;
		internal bool BuildCompletionLogged;

		// Invalidation logging rate-limit (first N invalidations per world are logged).
		internal int InvalidationLogCount;

		// Lifetime counters for the current world.
		internal int TotalRenderedCount;
		internal int TotalInvalidatedCount;
		internal int InvalidatedWhileOpenCount;
		internal int RenderedWhileOpenCount;
		internal int InvalidationsSinceHeartbeat;

		// Timing for heartbeat / open-duration reporting.
		internal long LastHeartbeatTimestamp;
		internal long MapOpenedTimestamp;

		/// <summary>Reset every counter/timestamp for a newly built world grid.</summary>
		internal void ResetForNewWorld(long now)
		{
			BuildStartTimestamp = now;
			BuildCompletionLogged = false;
			InvalidationLogCount = 0;
			TotalRenderedCount = 0;
			TotalInvalidatedCount = 0;
			InvalidatedWhileOpenCount = 0;
			RenderedWhileOpenCount = 0;
			InvalidationsSinceHeartbeat = 0;
			LastHeartbeatTimestamp = now;
			MapOpenedTimestamp = 0;
		}
	}
}
