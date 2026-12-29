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
	public partial class WorldMapCache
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


		private readonly ILog _logger;
		private readonly TileColorResolver _resolver;

		private MapChunk[] _chunks = Array.Empty<MapChunk>();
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

		// Diagnostic-only counters/timestamps (open/close, heartbeat, completion,
		// invalidation counts). They exist to distinguish the possible causes of
		// visible flicker from the log alone. Kept together in CacheLogState
		// (Map/Cache/Logging/) so the core state above stays lifecycle/rendering only.
		// NOTE: _mainThreadId / _pendingInvalidate are NOT logging state - they gate
		// texture work to the main thread - and live in Cache/ThreadContext.cs.
		private readonly CacheLogState _log = new();

		public WorldMapCache(ILog logger)
		{
			_logger = logger;
			_resolver = new TileColorResolver(new CompatLayer());
			// Main-thread id deliberately NOT captured here (see Cache/ThreadContext.cs):
			// it is captured on the first UpdateWork/DrawVisibleChunks call instead.
		}

		/// <summary>Fraction of chunks rendered for the current world, 0–1. Displayed by map</summary>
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
				// Defer to the next main-thread UpdateWork call: reading world identity
				// here could observe a half-loaded world (new id with old sizes), and
				// disposing textures is illegal off the main thread. Any pending
				// invalidation stays pending for UpdateWork to apply. (Calling
				// InvalidateWorld() here would also be wrong semantically: this method
				// cannot yet tell whether the world changed, stayed the same, or went
				// away - the main-thread identity check below decides that.)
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
			// on first load, this will be false. RebuildGridForCurrentWorld will be called.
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

			// Apply any completed server snapshots first (Phase 5): filling an empty
			// chunk with real data is the same kind of pop-in as first-load rendering,
			// never a change to an already-real chunk (merge rules in
			// ServerSnapshotInbox.cs). Runs while open or closed; checksum-driven
			// invalidation below remains closed-only (snapshot semantics).
			DrainServerSnapshots();

			ClearExpiredRenderFailures();

			double budgetMs = mapIsOpen ? BudgetMillisecondsWhileOpen : BudgetMillisecondsWhileClosed;
			long deadline = Stopwatch.GetTimestamp() + (long)(budgetMs / 1000.0 * Stopwatch.Frequency);

			// 1) Render missing chunks, nearest the player first.
			while (_renderedCount < _chunks.Length && Stopwatch.GetTimestamp() < deadline)
			{
				MapChunk next = FindNearestUnrenderedChunk();
				if (next == null)
				{
					break;
				}

				RenderChunk(next);
			}

			RecountRenderedChunksIfDrifted();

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

				CheckNextChunkChecksum(); // disposes invalid chunks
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
			_chunks = Array.Empty<MapChunk>();
			_chunksX = 0;
			_chunksY = 0;
			_renderedCount = 0;
			_checksumCursor = 0;
			_hasWorld = false;
			_log.BuildCompletionLogged = false;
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
			_chunks = new MapChunk[_chunksX * _chunksY];

			for (int chunkY = 0; chunkY < _chunksY; chunkY++)
			{
				for (int chunkX = 0; chunkX < _chunksX; chunkX++)
				{
					int tileX = chunkX * ChunkSizeTiles;
					int tileY = chunkY * ChunkSizeTiles;
					_chunks[chunkY * _chunksX + chunkX] = new MapChunk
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
			_log.ResetForNewWorld(Stopwatch.GetTimestamp());
			_hasWorld = true;

			LogGridBuilt();

			// The player may already be mid-visit (world just loaded); rendering starts
			// on the next UpdateWork call, nearest the player first.
		}

		private void DisposeAllChunkTextures()
		{
			foreach (MapChunk chunk in _chunks)
			{
				chunk.Texture?.Dispose();
				chunk.Texture = null;
			}
		}
	}
}
