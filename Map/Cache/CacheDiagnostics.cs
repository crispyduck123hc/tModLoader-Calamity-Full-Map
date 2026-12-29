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
			_log.MapOpenedTimestamp = Stopwatch.GetTimestamp();
			_log.LastHeartbeatTimestamp = _log.MapOpenedTimestamp;

			_logger?.Info(
				$"World map OPENED: {_renderedCount}/{_chunks.Length} chunks rendered " +
				$"(total rendered this world: {_log.TotalRenderedCount}, invalidated: {_log.TotalInvalidatedCount}, " +
				$"invalidated while open: {_log.InvalidatedWhileOpenCount}).");
		}
		/// <summary>Diagnostic: called when the map screen closes. Logs how long it was open and what changed meanwhile.</summary>
		public void NotifyMapClosed()
		{
			if (_log.MapOpenedTimestamp == 0)
			{
				return;
			}

			double openSeconds = (double)(Stopwatch.GetTimestamp() - _log.MapOpenedTimestamp) / Stopwatch.Frequency;
			_log.MapOpenedTimestamp = 0;

			_logger?.Info(
				$"World map CLOSED after {openSeconds:F1}s: {_renderedCount}/{_chunks.Length} chunks rendered, " +
				$"{_log.RenderedWhileOpenCount} chunks rendered while open, {_log.InvalidatedWhileOpenCount} invalidations while open (must be 0). " +
				$"Totals this world: rendered={_log.TotalRenderedCount}, invalidated={_log.TotalInvalidatedCount}.");
			_log.RenderedWhileOpenCount = 0;
		}
		/// <summary>Diagnostic: logged once when a new world grid is built (called from RebuildGridForCurrentWorld).</summary>
		private void LogGridBuilt()
		{
			_logger?.Info(
				$"World map cache grid built for '{_worldName}' ({_worldTilesX}x{_worldTilesY} tiles, {_chunks.Length} chunks, " +
				$"main thread captured: {_mainThreadId}, netMode: {Main.netMode}, dedServ: {Main.dedServ}, " +
				$"isListeningServerInProcess: {Netplay.IsListening}). " +
				"Host & Play launches a separate server process (Main.tServer); this client only holds synced sections - compare tile-density samples.");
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
			if (_log.LastHeartbeatTimestamp != 0 && now - _log.LastHeartbeatTimestamp < Stopwatch.Frequency * 5)
			{
				return;
			}

			_log.LastHeartbeatTimestamp = now;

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
				$"missing={_chunks.Length - _renderedCount}, renderedWhileOpen total={_log.RenderedWhileOpenCount}, " +
				$"invalidations since last heartbeat={_log.InvalidationsSinceHeartbeat}, total invalidated={_log.TotalInvalidatedCount}, " +
				$"invalidatedWhileOpen={_log.InvalidatedWhileOpenCount}, quarantined chunks={quarantinedCount}, " +
				$"bottomCornerSolidNow={SampleBottomCornerSolidNow():P0}.");
			_log.InvalidationsSinceHeartbeat = 0;
		}
		/// <summary>
		/// Diagnostic resample: solid-tile share of the bottom-left 256×256 corner
		/// *right now* (not the fraction stored at render time). Tracked in every
		/// heartbeat to show whether distant client tiles ever arrive while the
		/// player stays in one place, and to distinguish that from render-time data.
		/// </summary>
		private float SampleBottomCornerSolidNow()
		{
			if (_worldTilesX <= 0 || _worldTilesY <= 0)
			{
				return 0f;
			}

			int width = Math.Min(ChunkSizeTiles, _worldTilesX);
			int height = Math.Min(ChunkSizeTiles, _worldTilesY);
			int startY = _worldTilesY - height;
			int solid = 0;

			for (int y = startY; y < startY + height; y++)
			{
				for (int x = 0; x < width; x++)
				{
					if (Main.tile[x, y].HasTile)
					{
						solid++;
					}
				}
			}

			return (float)solid / (width * height);
		}

		private void LogBuildCompletionOnce()
		{
			if (_log.BuildCompletionLogged)
			{
				return;
			}

			_log.BuildCompletionLogged = true;

			if (_logger == null)
			{
				return;
			}

			double elapsedSeconds = (double)(Stopwatch.GetTimestamp() - _log.BuildStartTimestamp) / Stopwatch.Frequency;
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
