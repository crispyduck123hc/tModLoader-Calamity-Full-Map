using System.Diagnostics;
using Terraria;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Partial of <see cref="WorldMapCache"/>: detecting tile changes after a chunk
	/// was rendered. Checksums are only re-verified while the map is closed
	/// (snapshot semantics); repeated rapid changes quarantine a chunk instead of
	/// re-render looping. See WorldMapCache.cs for the shared state and lifecycle.
	/// </summary>
	public partial class WorldMapCache
	{
		private void CheckNextChunkChecksum()
		{
			if (_chunks.Length == 0)
			{
				return;
			}

			MapChunk chunk = _chunks[_checksumCursor];
			_checksumCursor = (_checksumCursor + 1) % _chunks.Length;

			if (chunk.Texture == null)
			{
				return;
			}

			// A chunk rendered a moment ago is not re-checked for changes yet. This
			// grace period stops any fast-changing tile data from invalidating and
			// re-rendering the same chunk in a flickering loop; it will be checked
			// again on the next rotation once it is older than this.
			long renderAgeTicks = Stopwatch.GetTimestamp() - chunk.RenderedTimestamp;
			if (renderAgeTicks < Stopwatch.Frequency / 2)
			{
				return;
			}

			if (ComputeChecksum(chunk) == chunk.Checksum)
			{
				return;
			}

			long now = Stopwatch.GetTimestamp();

			// Anti-loop quarantine: if this chunk already invalidated very recently,
			// something in it changes at a flicker rate (whatever the cause). Keep the
			// current image and stop re-checking it for 30 seconds instead of
			// invalidate/re-render looping. Real edits still show after quarantine.
			if (now < chunk.QuarantinedUntilTimestamp)
			{
				return;
			}

			if (chunk.LastInvalidatedTimestamp != 0
				&& now - chunk.LastInvalidatedTimestamp < Stopwatch.Frequency * 5)
			{
				chunk.QuarantinedUntilTimestamp = now + Stopwatch.Frequency * 30;
				_logger?.Warn(
					$"World map chunk ({chunk.TileX}, {chunk.TileY}) kept changing its checksum; " +
					"quarantined for 30s instead of re-render looping.");
				return;
			}

			chunk.LastInvalidatedTimestamp = now;
			_log.TotalInvalidatedCount++;
			_log.InvalidationsSinceHeartbeat++;

			if (MapPresenter.IsOpen)
			{
				_log.InvalidatedWhileOpenCount++;
				_logger?.Error(
					$"World map chunk ({chunk.TileX}, {chunk.TileY}) invalidated WHILE OPEN - " +
					"this should be impossible under snapshot semantics; please report this line.");
			}

			if (_log.InvalidationLogCount < 25)
			{
				_log.InvalidationLogCount++;
				_logger?.Info(
					$"World map chunk ({chunk.TileX}, {chunk.TileY}) invalidated by checksum " +
					$"(#{_log.InvalidationLogCount} this world, tiles-present was {chunk.HasTileFraction:P0}, now {CountHasTileFraction(chunk):P0}) " +
					"and queued for re-render.");
			}

			// Tiles in this chunk changed since it was rendered: drop the stale
			// image; UpdateWork will re-render it (nearest-first) right away.
			// Note: _log.BuildCompletionLogged is deliberately NOT reset here, so the
			// completion line is logged once per world with the true elapsed time
			// instead of repeating after every single-chunk re-render.
			chunk.Texture.Dispose();
			chunk.Texture = null;
			_renderedCount--;
		}
		private float CountHasTileFraction(MapChunk chunk)
		{
			int hasTileCount = 0;

			for (int y = 0; y < chunk.HeightTiles; y++)
			{
				for (int x = 0; x < chunk.WidthTiles; x++)
				{
					if (Main.tile[chunk.TileX + x, chunk.TileY + y].HasTile)
					{
						hasTileCount++;
					}
				}
			}

			return (float)hasTileCount / (chunk.WidthTiles * chunk.HeightTiles);
		}
		private ulong ComputeChecksum(MapChunk chunk)
		{
			ulong checksum = 1469598103934665603UL;

			for (int y = 0; y < chunk.HeightTiles; y++)
			{
				for (int x = 0; x < chunk.WidthTiles; x++)
				{
					checksum = MixChecksum(checksum, Main.tile[chunk.TileX + x, chunk.TileY + y]);
				}
			}

			return checksum;
		}
		private static ulong MixChecksum(ulong checksum, Tile tile)
		{
			// Only stable, colour-determining fields are included. Deliberately NOT
			// included: tile/wall frame coordinates (animated tiles cycle frames
			// constantly), exact liquid amount (flowing liquid fluctuates), and slope
			// (hammering a block sloped does not change its map colour). Including any
			// of those made chunks "change" forever and flicker between placeholder
			// and rendered image. Tile type, wall type, paint, and liquid type change
			// only on real edits (mining, building, painting, flooding a dry tile),
			// so those are still detected and re-rendered.
			ulong value = tile.TileType
				| ((ulong)tile.WallType << 20)
				| ((ulong)tile.LiquidType << 40)
				| ((ulong)tile.TileColor << 44)
				| ((ulong)tile.WallColor << 52);

			if (tile.HasTile)
			{
				value |= 1UL << 39;
			}

			checksum ^= value;
			checksum *= 1099511628211UL; // FNV prime
			return checksum;
		}
	}
}
