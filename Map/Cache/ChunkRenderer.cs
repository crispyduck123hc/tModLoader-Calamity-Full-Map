using System;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Partial of <see cref="WorldMapCache"/>: turning tiles into chunk textures —
	/// finding the nearest unrendered chunk, rendering it, retrying failures after
	/// a delay, and self-healing the rendered count. See WorldMapCache.cs for the
	/// shared state and lifecycle.
	/// </summary>
	public partial class WorldMapCache
	{
		private MapChunk FindNearestUnrenderedChunk()
		{
			Player player = Main.LocalPlayer;
			Vector2 focusTile = player != null && player.active
				? new Vector2(player.Center.X / 16f, player.Center.Y / 16f)
				: new Vector2(_worldTilesX / 2f, _worldTilesY / 2f);

			MapChunk nearest = null;
			float nearestDistanceSquared = float.MaxValue;

			foreach (MapChunk chunk in _chunks)
			{
				if (chunk.Texture != null || chunk.RenderFailed)
				{
					continue;
				}

				Vector2 chunkCentre = new Vector2(
					chunk.TileX + chunk.WidthTiles / 2f,
					chunk.TileY + chunk.HeightTiles / 2f);
				float distanceSquared = Vector2.DistanceSquared(chunkCentre, focusTile);

				if (distanceSquared < nearestDistanceSquared)
				{
					nearestDistanceSquared = distanceSquared;
					nearest = chunk;
				}
			}

			return nearest;
		}
		private void RenderChunk(MapChunk chunk)
		{
			// A single bad chunk (for example a tile type whose colour computation
			// throws on a multiplayer client) must never break the whole UI update:
			// failures are caught, logged with the chunk position, and retried after
			// a delay instead of throwing every tick.
			try
			{
			var pixels = new Color[chunk.WidthTiles * chunk.HeightTiles];
			ulong checksum = 1469598103934665603UL; // FNV-1a offset basis
			int hasTileCount = 0;

			for (int y = 0; y < chunk.HeightTiles; y++)
			{
				for (int x = 0; x < chunk.WidthTiles; x++)
				{
					int tileX = chunk.TileX + x;
					int tileY = chunk.TileY + y;

					Tile tile = Main.tile[tileX, tileY];
					checksum = MixChecksum(checksum, tile);
					if (tile.HasTile)
					{
						hasTileCount++;
					}

					pixels[y * chunk.WidthTiles + x] = _resolver.Resolve(tileX, tileY);
				}
			}

			chunk.HasTileFraction = (float)hasTileCount / (chunk.WidthTiles * chunk.HeightTiles);

			// Create the replacement first, dispose the old image second: if creation
			// fails, the chunk keeps its previous texture instead of a disposed one.
			Texture2D newTexture = new Texture2D(Main.graphics.GraphicsDevice, chunk.WidthTiles, chunk.HeightTiles);
			try
			{
				newTexture.SetData(pixels);
			}
			catch
			{
				newTexture.Dispose();
				throw;
			}

			chunk.Texture?.Dispose();
			chunk.Texture = newTexture;
			chunk.Checksum = checksum;
			chunk.RenderedTimestamp = Stopwatch.GetTimestamp();
			chunk.Source = IsLikelyUnsyncedFromClient(chunk) ? MapChunkSource.EmptyClient : MapChunkSource.ClientLive;

			if (_renderedCount < _chunks.Length)
			{
				_renderedCount++;
			}

			_log.TotalRenderedCount++;

			if (MapPresenter.IsOpen)
			{
				_log.RenderedWhileOpenCount++;
				_logger?.Debug(
					$"Rendered chunk ({chunk.TileX}, {chunk.TileY}) WHILE OPEN: {_renderedCount}/{_chunks.Length} rendered.");
			}

			if (_renderedCount == 1)
			{
				_logger?.Debug("First world map chunk rendered.");
			}
			}
			catch (Exception ex)
			{
				_logger?.Error(
					$"World map chunk ({chunk.TileX}, {chunk.TileY}) failed to render; " +
					$"it will be retried after a delay instead of every tick: {ex}");

				chunk.Texture?.Dispose();
				chunk.Texture = null;
				chunk.Source = MapChunkSource.Unknown;
				chunk.RenderFailed = true;
				chunk.RetryAfterTimestamp = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 60;

				// Count as handled so progress can complete; the retry path in
				// UpdateWork un-counts it when the delay expires.
				if (_renderedCount < _chunks.Length)
				{
					_renderedCount++;
				}
			}
		}

		/// <summary>
		/// Heuristic for classifying a freshly client-rendered chunk: essentially
		/// no solid tiles at any depth means the section probably has not synced
		/// yet (or is legitimately empty sky/cave, in which case a server snapshot
		/// of the same emptiness is harmless). Such chunks are eligible to be
		/// overridden by a server snapshot. See ChunkClassification.
		/// </summary>
		private static bool IsLikelyUnsyncedFromClient(MapChunk chunk)
		{
			return ChunkClassification.IsLikelyUnsynced(chunk.HasTileFraction);
		}

		/// <summary>Re-enable chunks whose render-failure retry delay has expired.</summary>
		private void ClearExpiredRenderFailures()
		{
			long retryNow = Stopwatch.GetTimestamp();
			foreach (MapChunk chunk in _chunks)
			{
				if (chunk.RenderFailed && retryNow >= chunk.RetryAfterTimestamp)
				{
					chunk.RenderFailed = false;
					if (_renderedCount > 0)
					{
						_renderedCount--;
					}
				}
			}
		}

		/// <summary>
		/// Self-heal the rendered count if it ever drifts from the actual chunk
		/// textures (for example after a failed texture creation): if no chunk is
		/// waiting to render but the count says some are missing, recount.
		/// </summary>
		private void RecountRenderedChunksIfDrifted()
		{
			if (_renderedCount < _chunks.Length && FindNearestUnrenderedChunk() == null)
			{
				int actualCount = 0;
				foreach (MapChunk chunk in _chunks)
				{
					if (chunk.Texture != null || chunk.RenderFailed)
					{
						actualCount++;
					}
				}

				if (actualCount != _renderedCount)
				{
					_logger?.Warn(
						$"World map rendered-count drift corrected: counted {_renderedCount}, actual {actualCount}.");
					_renderedCount = actualCount;
				}
			}
		}

	}
}
