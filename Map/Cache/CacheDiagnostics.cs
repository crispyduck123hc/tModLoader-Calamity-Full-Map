using System;
using System.Diagnostics;
using Terraria;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Partial of <see cref="WorldMapCache"/>: diagnostic logging only — open/close
	/// notifications, the 5-second heartbeat, one-time completion reporting, and
	/// tile-density samples used to tell synced from unsynced multiplayer sections
	/// apart. None of this affects rendering behaviour. See WorldMapCache.cs for
	/// the shared state and lifecycle.
	/// </summary>
	public partial class WorldMapCache
	{
		/// <summary>
		/// Do a bounded slice of rendering work: chunks still missing nearest the player
		/// first, then (once complete) checksum re-verification of changed tiles.
		/// </summary>
		/// <summary>Diagnostic: called when the map screen opens. Logs the snapshot state.</summary>
		public void NotifyMapOpened()
		{
			_mapOpenedTimestamp = Stopwatch.GetTimestamp();
			_lastHeartbeatTimestamp = _mapOpenedTimestamp;

			_logger?.Info(
				$"World map OPENED: {_renderedCount}/{_chunks.Length} chunks rendered " +
				$"(total rendered this world: {_totalRenderedCount}, invalidated: {_totalInvalidatedCount}, " +
				$"invalidated while open: {_invalidatedWhileOpenCount}).");
		}
		/// <summary>Diagnostic: called when the map screen closes. Logs how long it was open and what changed meanwhile.</summary>
		public void NotifyMapClosed()
		{
			if (_mapOpenedTimestamp == 0)
			{
				return;
			}

			double openSeconds = (double)(Stopwatch.GetTimestamp() - _mapOpenedTimestamp) / Stopwatch.Frequency;
			_mapOpenedTimestamp = 0;

			_logger?.Info(
				$"World map CLOSED after {openSeconds:F1}s: {_renderedCount}/{_chunks.Length} chunks rendered, " +
				$"{_renderedWhileOpenCount} chunks rendered while open, {_invalidatedWhileOpenCount} invalidations while open (must be 0). " +
				$"Totals this world: rendered={_totalRenderedCount}, invalidated={_totalInvalidatedCount}.");
			_renderedWhileOpenCount = 0;
		}
		/// <summary>
		/// Diagnostic heartbeat, at most once every 5 seconds while in a world. Reading
		/// a run of these distinguishes the flicker causes: "rendered while open"
		/// climbing = first-load pop-in; "invalidations since last heartbeat" climbing
		/// while closed = background churn; "invalidated while open" above 0 = bug in
		/// snapshot semantics (also logged as an error at the moment it happens).
		/// </summary>
		private void LogHeartbeatIfDue(bool mapIsOpen)
		{
			long now = Stopwatch.GetTimestamp();
			if (_lastHeartbeatTimestamp != 0 && now - _lastHeartbeatTimestamp < Stopwatch.Frequency * 5)
			{
				return;
			}

			_lastHeartbeatTimestamp = now;

			int quarantinedCount = 0;
			foreach (MapChunk chunk in _chunks)
			{
				if (now < chunk.QuarantinedUntilTimestamp)
				{
					quarantinedCount++;
				}
			}

			_logger?.Info(
				$"World map heartbeat (open={mapIsOpen}): rendered {_renderedCount}/{_chunks.Length}, " +
				$"missing={_chunks.Length - _renderedCount}, renderedWhileOpen total={_renderedWhileOpenCount}, " +
				$"invalidations since last heartbeat={_invalidationsSinceHeartbeat}, total invalidated={_totalInvalidatedCount}, " +
				$"invalidatedWhileOpen={_invalidatedWhileOpenCount}, quarantined chunks={quarantinedCount}.");
			_invalidationsSinceHeartbeat = 0;
		}
		private void LogBuildCompletionOnce()
		{
			if (_buildCompletionLogged)
			{
				return;
			}

			_buildCompletionLogged = true;

			if (_logger == null)
			{
				return;
			}

			double elapsedSeconds = (double)(Stopwatch.GetTimestamp() - _buildStartTimestamp) / Stopwatch.Frequency;
			_logger.Info(
				$"Full world map rendered: {_worldTilesX * _worldTilesY:N0} tiles " +
				$"({_chunks.Length} chunks) in {elapsedSeconds:F2}s of spread-out rendering work.");
			LogTileDensitySamples();
		}
		/// <summary>
		/// Diagnostic: report the share of solid tiles in a few sample chunks (player
		/// chunk and the four corners) at first completion. In multiplayer, distant
		/// sections the server has not synced to this client yet render from empty
		/// tile data (near 0% solid tiles underground), while locally synced chunks
		/// are mostly solid. Comparing these numbers confirms or rules out that cause.
		/// </summary>
		private void LogTileDensitySamples()
		{
			if (_chunks.Length == 0)
			{
				return;
			}

			string Sample(int chunkX, int chunkY)
			{
				MapChunk chunk = _chunks[chunkY * _chunksX + chunkX];
				return $"({chunk.TileX},{chunk.TileY})={chunk.HasTileFraction:P0} solid";
			}

			Player player = Main.LocalPlayer;
			int playerChunkX = 0;
			int playerChunkY = 0;
			if (player != null && player.active)
			{
				playerChunkX = Math.Min(_chunksX - 1, Math.Max(0, (int)(player.Center.X / 16f) / ChunkSizeTiles));
				playerChunkY = Math.Min(_chunksY - 1, Math.Max(0, (int)(player.Center.Y / 16f) / ChunkSizeTiles));
			}

			_logger?.Info(
				$"World map tile-density samples: player {Sample(playerChunkX, playerChunkY)}, " +
				$"corners {Sample(0, 0)}, {Sample(_chunksX - 1, 0)}, {Sample(0, _chunksY - 1)}, {Sample(_chunksX - 1, _chunksY - 1)}. " +
				"Underground chunks with ~0% solid tiles on a multiplayer client indicate the server had not synced those sections when they rendered.");
		}
	}
}
