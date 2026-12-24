using System;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using CalamityFullMap.Compat;
using log4net;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Rendered-image cache for the whole world (Phase 2 core).
	///
	/// A large world is about 8,400 × 2,400 tiles ≈ 20 million tiles, so tiles are
	/// rendered once into small <see cref="Texture2D"/> images ("chunks", 256×256 tiles
	/// each) and the screen only draws the chunks currently visible. Rendering happens
	/// progressively under a small time budget per update — nearest the player first —
	/// so opening the map paints immediately (rendered chunks plus placeholders for the
	/// rest) and completes in the background, including while the map is closed.
	///
	/// Tiles change constantly (mining, building), so each chunk also stores a
	/// checksum of its tiles taken at render time. There is no single "tile
	/// changed" event in tModLoader to hook, so polling checksums is the reliable
	/// way to notice changes — but it is only done **while the map is closed**.
	/// While the map is open the displayed image is a frozen snapshot: rendered
	/// chunks never change or disappear under the player (which is what caused
	/// visible flicker sweeps). Changes are picked up by the background checks
	/// and presented fresh on the next open. The only work still done while open
	/// is completing chunks that have never rendered yet (first load), which
	/// only replaces placeholders, never existing imagery.
	///
	/// Lifecycle: the cache is keyed to one world's identity (world id + size + name).
	/// Any change of world or subworld disposes every texture and starts again; the
	/// owning system also calls <see cref="InvalidateWorld"/> on world unload and
	/// disposes everything on mod unload. Textures are never leaked across worlds.
	///
	/// All work here is client-side rendering only: no tile is written and nothing is
	/// sent over the network.
	/// </summary>
	public class WorldMapCache
	{
		private const int ChunkSizeTiles = 256;

		// Per-update time budgets. One chunk is the smallest unit of work, so a single
		// chunk may exceed the budget slightly; the totals are what matter: rendering a
		// large world takes well under a second of spread-out work, and the open-map
		// budget keeps the visible area fresh first.
		private const double BudgetMillisecondsWhileOpen = 8.0;
		private const double BudgetMillisecondsWhileClosed = 3.0;

		// How many chunk checksums to re-verify per update once everything is rendered.
		private const int ChecksumsPerUpdateWhileOpen = 12;
		private const int ChecksumsPerUpdateWhileClosed = 2;

		private sealed class Chunk
		{
			public int TileX;
			public int TileY;
			public int WidthTiles;
			public int HeightTiles;
			public Texture2D Texture;
			public ulong Checksum;
			public long RenderedTimestamp;
			public long LastInvalidatedTimestamp;
			public long QuarantinedUntilTimestamp;
		}

		private readonly ILog _logger;
		private readonly TileColorResolver _resolver;

		private Chunk[] _chunks = Array.Empty<Chunk>();
		private int _chunksX;
		private int _chunksY;
		private int _renderedCount;
		private int _checksumCursor;
		private int _checkBudgetThisUpdate;

		private bool _hasWorld;
		private int _worldId;
		private string _worldName;
		private int _worldTilesX;
		private int _worldTilesY;

		private long _buildStartTimestamp;
		private bool _buildCompletionLogged;
		private int _invalidationLogCount;

		// Diagnostic counters (see NotifyMapOpened/LogHeartbeatIfDue). They exist to
		// distinguish the possible causes of visible flicker from the log alone:
		// pop-in of never-rendered chunks, background invalidation, or (should be
		// impossible now) invalidation while the map is open.
		private int _totalRenderedCount;
		private int _totalInvalidatedCount;
		private int _invalidatedWhileOpenCount;
		private int _renderedWhileOpenCount;
		private int _invalidationsSinceHeartbeat;
		private long _lastHeartbeatTimestamp;
		private long _mapOpenedTimestamp;

		// Texture creation/disposal are graphics operations and may only run on the
		// game's main thread. World load/unload hooks can run on a background loading
		// thread, so lifecycle requests arriving there are deferred (flags below) and
		// applied by UpdateWork on the main thread instead.
		private int _mainThreadId; // 0 until captured on the first main-thread call
		private bool _pendingInvalidate;

		public WorldMapCache(ILog logger)
		{
			_logger = logger;
			_resolver = new TileColorResolver(new CompatLayer());
			// _mainThreadId deliberately NOT captured here: whichever thread happens
			// to construct this cache during mod load is not guaranteed to be the
			// game's main thread. It is captured on the first UpdateWork/DrawVisible-
			// Chunks call instead — those run on the main thread by definition (game
			// update and draw). Until captured, IsMainThread is false and lifecycle
			// requests are deferred, which is the safe direction.
		}

		private bool IsMainThread => _mainThreadId != 0 && Environment.CurrentManagedThreadId == _mainThreadId;

		private void CaptureMainThreadIfNeeded()
		{
			if (_mainThreadId == 0)
			{
				_mainThreadId = Environment.CurrentManagedThreadId;
			}
		}

		/// <summary>Fraction of chunks rendered for the current world, 0–1.</summary>
		public float RenderProgress => _chunks.Length == 0
			? 1f
			: (float)_renderedCount / _chunks.Length;

		/// <summary>Whether every chunk of the current world has been rendered.</summary>
		public bool IsComplete => _hasWorld && _renderedCount >= _chunks.Length;

		/// <summary>
		/// Make sure the chunk grid matches the world currently loaded. Safe (and cheap)
		/// to call every update: when the world identity is unchanged this is a compare.
		/// </summary>
		public void EnsureWorldIdentity()
		{
			if (!IsMainThread)
			{
				_pendingInvalidate = false;
				return;
			}

			if (!IsInClientWorld())
			{
				if (_hasWorld)
				{
					InvalidateWorld();
				}

				return;
			}

			bool sameWorld = _hasWorld
				&& Main.worldID == _worldId
				&& Main.maxTilesX == _worldTilesX
				&& Main.maxTilesY == _worldTilesY
				&& Main.worldName == _worldName;

			if (sameWorld)
			{
				return;
			}

			RebuildGridForCurrentWorld();
		}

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

		public void UpdateWork(bool mapIsOpen)
		{
			CaptureMainThreadIfNeeded();

			// Apply any lifecycle request deferred from a background thread (see
			// IsMainThread). This method runs from the UI update, on the main thread.
			if (_pendingInvalidate)
			{
				_pendingInvalidate = false;
				InvalidateWorld();
			}

			EnsureWorldIdentity();
			if (!_hasWorld || _chunks.Length == 0)
			{
				return;
			}

			LogHeartbeatIfDue(mapIsOpen);

			double budgetMs = mapIsOpen ? BudgetMillisecondsWhileOpen : BudgetMillisecondsWhileClosed;
			long deadline = Stopwatch.GetTimestamp() + (long)(budgetMs / 1000.0 * Stopwatch.Frequency);

			// 1) Render missing chunks, nearest the player first.
			while (_renderedCount < _chunks.Length && Stopwatch.GetTimestamp() < deadline)
			{
				Chunk next = FindNearestUnrenderedChunk();
				if (next == null)
				{
					break;
				}

				RenderChunk(next);
			}

			if (_renderedCount >= _chunks.Length)
			{
				LogBuildCompletionOnce();
			}

			// Snapshot semantics: while the map is open, stop here. No checksum
			// invalidation happens on screen, so the image the player opened cannot
			// flicker or change under them. Refreshing resumes below, in the
			// background, whenever the map is closed.
			if (mapIsOpen)
			{
				return;
			}

			// 2) Re-verify checksums in a rotating slice (closed-map background only;
			//    see the snapshot note above) so the next open shows fresh tiles.
			_checkBudgetThisUpdate = ChecksumsPerUpdateWhileClosed;
			for (int checkedCount = 0; checkedCount < _checkBudgetThisUpdate; checkedCount++)
			{
				if (Stopwatch.GetTimestamp() >= deadline)
				{
					break;
				}

				CheckNextChunkChecksum();
			}
		}

		/// <summary>
		/// Draw every chunk intersecting the visible tile range, using the same camera
		/// model as <c>UI.FullWorldMapUIState</c>: screen = (tile − topLeftTile) × zoom,
		/// with one texture pixel per tile. Unrendered chunks draw as a placeholder
		/// rectangle so progress is visible.
		/// </summary>
		public void DrawVisibleChunks(SpriteBatch spriteBatch, Vector2 topLeftTile, float zoom, Vector2 viewportSize)
		{
			CaptureMainThreadIfNeeded();

			if (!_hasWorld || _chunks.Length == 0 || zoom <= 0f)
			{
				return;
			}

			Vector2 viewTiles = viewportSize / zoom;
			int firstTileX = Math.Max(0, (int)Math.Floor(topLeftTile.X));
			int firstTileY = Math.Max(0, (int)Math.Floor(topLeftTile.Y));
			int lastTileX = Math.Min(_worldTilesX - 1, (int)Math.Ceiling(topLeftTile.X + viewTiles.X));
			int lastTileY = Math.Min(_worldTilesY - 1, (int)Math.Ceiling(topLeftTile.Y + viewTiles.Y));

			if (lastTileX < firstTileX || lastTileY < firstTileY)
			{
				return;
			}

			int firstChunkX = firstTileX / ChunkSizeTiles;
			int lastChunkX = lastTileX / ChunkSizeTiles;
			int firstChunkY = firstTileY / ChunkSizeTiles;
			int lastChunkY = lastTileY / ChunkSizeTiles;

			for (int chunkY = firstChunkY; chunkY <= lastChunkY; chunkY++)
			{
				for (int chunkX = firstChunkX; chunkX <= lastChunkX; chunkX++)
				{
					Chunk chunk = _chunks[chunkY * _chunksX + chunkX];
					Vector2 screenTopLeft = (new Vector2(chunk.TileX, chunk.TileY) - topLeftTile) * zoom;

					if (chunk.Texture != null)
					{
						spriteBatch.Draw(
							chunk.Texture,
							screenTopLeft,
							null,
							Color.White,
							0f,
							Vector2.Zero,
							zoom,
							SpriteEffects.None,
							0f);
					}
					else
					{
						DrawPlaceholderChunk(
							spriteBatch,
							screenTopLeft,
							chunk.WidthTiles * zoom,
							chunk.HeightTiles * zoom);
					}
				}
			}
		}

		/// <summary>
		/// Dispose every chunk texture and forget the current world. If called from a
		/// background thread (world unload during loading), disposal is deferred to
		/// the next main-thread <see cref="UpdateWork"/> call.
		/// </summary>
		public void InvalidateWorld()
		{
			if (!IsMainThread)
			{
				_pendingInvalidate = true;
				return;
			}

			_pendingInvalidate = false;
			DisposeAllChunkTextures();
			_chunks = Array.Empty<Chunk>();
			_chunksX = 0;
			_chunksY = 0;
			_renderedCount = 0;
			_checksumCursor = 0;
			_hasWorld = false;
			_buildCompletionLogged = false;
		}

		private static bool IsInClientWorld()
		{
			return Main.netMode != NetmodeID.Server
				&& !Main.gameMenu
				&& Main.maxTilesX > 0
				&& Main.maxTilesY > 0;
		}

		private void RebuildGridForCurrentWorld()
		{
			DisposeAllChunkTextures();

			_worldId = Main.worldID;
			_worldName = Main.worldName;
			_worldTilesX = Main.maxTilesX;
			_worldTilesY = Main.maxTilesY;

			_chunksX = (_worldTilesX + ChunkSizeTiles - 1) / ChunkSizeTiles;
			_chunksY = (_worldTilesY + ChunkSizeTiles - 1) / ChunkSizeTiles;
			_chunks = new Chunk[_chunksX * _chunksY];

			for (int chunkY = 0; chunkY < _chunksY; chunkY++)
			{
				for (int chunkX = 0; chunkX < _chunksX; chunkX++)
				{
					int tileX = chunkX * ChunkSizeTiles;
					int tileY = chunkY * ChunkSizeTiles;
					_chunks[chunkY * _chunksX + chunkX] = new Chunk
					{
						TileX = tileX,
						TileY = tileY,
						WidthTiles = Math.Min(ChunkSizeTiles, _worldTilesX - tileX),
						HeightTiles = Math.Min(ChunkSizeTiles, _worldTilesY - tileY),
					};
				}
			}

			_renderedCount = 0;
			_checksumCursor = 0;
			_invalidationLogCount = 0;
			_totalRenderedCount = 0;
			_totalInvalidatedCount = 0;
			_invalidatedWhileOpenCount = 0;
			_renderedWhileOpenCount = 0;
			_invalidationsSinceHeartbeat = 0;
			_lastHeartbeatTimestamp = Stopwatch.GetTimestamp();
			_mapOpenedTimestamp = 0;
			_hasWorld = true;
			_buildCompletionLogged = false;
			_buildStartTimestamp = Stopwatch.GetTimestamp();

			_logger?.Info(
				$"World map cache grid built for '{_worldName}' ({_worldTilesX}x{_worldTilesY} tiles, {_chunks.Length} chunks, main thread captured: {_mainThreadId}).");

			// The player may already be mid-visit (world just loaded); rendering starts
			// on the next UpdateWork call, nearest the player first.
		}

		private Chunk FindNearestUnrenderedChunk()
		{
			Player player = Main.LocalPlayer;
			Vector2 focusTile = player != null && player.active
				? new Vector2(player.Center.X / 16f, player.Center.Y / 16f)
				: new Vector2(_worldTilesX / 2f, _worldTilesY / 2f);

			Chunk nearest = null;
			float nearestDistanceSquared = float.MaxValue;

			foreach (Chunk chunk in _chunks)
			{
				if (chunk.Texture != null)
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

		private void RenderChunk(Chunk chunk)
		{
			var pixels = new Color[chunk.WidthTiles * chunk.HeightTiles];
			ulong checksum = 1469598103934665603UL; // FNV-1a offset basis

			for (int y = 0; y < chunk.HeightTiles; y++)
			{
				for (int x = 0; x < chunk.WidthTiles; x++)
				{
					int tileX = chunk.TileX + x;
					int tileY = chunk.TileY + y;

					checksum = MixChecksum(checksum, Main.tile[tileX, tileY]);
					pixels[y * chunk.WidthTiles + x] = _resolver.Resolve(tileX, tileY);
				}
			}

			chunk.Texture?.Dispose();
			chunk.Texture = new Texture2D(Main.graphics.GraphicsDevice, chunk.WidthTiles, chunk.HeightTiles);
			chunk.Texture.SetData(pixels);
			chunk.Checksum = checksum;
			chunk.RenderedTimestamp = Stopwatch.GetTimestamp();

			if (_renderedCount < _chunks.Length)
			{
				_renderedCount++;
			}

			_totalRenderedCount++;

			if (MapPresenter.IsOpen)
			{
				_renderedWhileOpenCount++;
				_logger?.Debug(
					$"Rendered chunk ({chunk.TileX}, {chunk.TileY}) WHILE OPEN: {_renderedCount}/{_chunks.Length} rendered.");
			}

			if (_renderedCount == 1)
			{
				_logger?.Debug("First world map chunk rendered.");
			}
		}

		private void CheckNextChunkChecksum()
		{
			if (_chunks.Length == 0)
			{
				return;
			}

			Chunk chunk = _chunks[_checksumCursor];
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
			_totalInvalidatedCount++;
			_invalidationsSinceHeartbeat++;

			if (MapPresenter.IsOpen)
			{
				_invalidatedWhileOpenCount++;
				_logger?.Error(
					$"World map chunk ({chunk.TileX}, {chunk.TileY}) invalidated WHILE OPEN - " +
					"this should be impossible under snapshot semantics; please report this line.");
			}

			if (_invalidationLogCount < 10)
			{
				_invalidationLogCount++;
				_logger?.Info(
					$"World map chunk ({chunk.TileX}, {chunk.TileY}) invalidated by checksum " +
					$"(#{_invalidationLogCount} this world) and queued for re-render.");
			}

			// Tiles in this chunk changed since it was rendered: drop the stale
			// image; UpdateWork will re-render it (nearest-first) right away.
			chunk.Texture.Dispose();
			chunk.Texture = null;
			_renderedCount--;
			_buildCompletionLogged = false;
			_buildStartTimestamp = Stopwatch.GetTimestamp();
		}

		private ulong ComputeChecksum(Chunk chunk)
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

		private static void DrawPlaceholderChunk(SpriteBatch spriteBatch, Vector2 topLeft, float width, float height)
		{
			int x = (int)Math.Round(topLeft.X);
			int y = (int)Math.Round(topLeft.Y);
			int w = Math.Max(1, (int)Math.Round(width));
			int h = Math.Max(1, (int)Math.Round(height));

			spriteBatch.Draw(
				Terraria.GameContent.TextureAssets.MagicPixel.Value,
				new Rectangle(x, y, w, h),
				new Color(52, 64, 84, 255));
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
			foreach (Chunk chunk in _chunks)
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
		}

		private void DisposeAllChunkTextures()
		{
			foreach (Chunk chunk in _chunks)
			{
				chunk.Texture?.Dispose();
				chunk.Texture = null;
			}
		}
	}
}
