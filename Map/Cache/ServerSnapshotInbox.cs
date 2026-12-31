using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Partial of <see cref="WorldMapCache"/>: Phase 5 server-assisted reveal —
	/// receiving server-sent chunk snapshots and merging them with client-rendered
	/// chunks.
	///
	/// Merge rules (see MapChunkSource):
	/// - A server snapshot replaces `Unknown` and `EmptyClient` chunks, and older
	///   `ServerSnapshot` chunks. It never replaces `ClientLive` chunks: live
	///   synced client tiles are fresher than any snapshot.
	/// - The checksum tracker promotes a `ServerSnapshot` chunk to client rendering
	///   once real client tiles arrive (see ChecksumTracker.cs).
	///
	/// Threading: strip packets arrive on the network receive path, so
	/// `EnqueueServerStrip` only assembles buffers under a lock and queues finished
	/// snapshots. Textures are created only in `ApplyServerSnapshot`, called from
	/// `DrainServerSnapshots` inside `UpdateWork` on the main thread.
	/// </summary>
	public partial class WorldMapCache
	{
		private const int MaxServerSnapshotsAppliedPerUpdate = 2;

		private sealed class ChunkAssembly
		{
			public long Sequence;
			public int Width;
			public int Height;
			public float SolidFraction;
			public ulong FieldsChecksum;
			public TileField[] Tiles;
			public bool[] RowDone;
			public int RowsCompleted;
		}

		private readonly ConcurrentQueue<ServerChunkSnapshot> _serverInbox = new();
		private bool _loggedFirstSnapshotApplied;
		private readonly Dictionary<(int, int, long), ChunkAssembly> _assemblies = new();
		private readonly object _assemblyLock = new();

		/// <summary>
		/// Feed one strip of a server snapshot (called from packet handling, any thread).
		/// When every row of the chunk has arrived, the completed snapshot is queued
		/// for application on the main thread.
		/// </summary>
		internal void EnqueueServerStrip(long sequence, ulong fieldsChecksum, int chunkTileX, int chunkTileY, int width, int height, float solidFraction, int rowStart, int rowCount, TileField[] stripTiles)
		{
			ServerChunkSnapshot completed = null;

			lock (_assemblyLock)
			{
				var key = (chunkTileX, chunkTileY, sequence);
				if (!_assemblies.TryGetValue(key, out ChunkAssembly assembly))
				{
					assembly = new ChunkAssembly
					{
						Sequence = sequence,
						Width = width,
						Height = height,
						SolidFraction = solidFraction,
						FieldsChecksum = fieldsChecksum,
						Tiles = new TileField[width * height],
						RowDone = new bool[height],
					};
					_assemblies[key] = assembly;
				}

				if (rowStart < 0 || rowStart + rowCount > height || stripTiles.Length != rowCount * width)
				{
					return;
				}

				for (int y = 0; y < rowCount; y++)
				{
					if (assembly.RowDone[rowStart + y])
					{
						continue;
					}

					Array.Copy(stripTiles, y * width, assembly.Tiles, (rowStart + y) * width, width);
					assembly.RowDone[rowStart + y] = true;
					assembly.RowsCompleted++;
				}

				if (assembly.RowsCompleted >= height)
				{
					_assemblies.Remove(key);
					completed = new ServerChunkSnapshot
					{
						ChunkTileX = chunkTileX,
						ChunkTileY = chunkTileY,
						Width = width,
						Height = height,
						Sequence = sequence,
						SolidFraction = solidFraction,
						FieldsChecksum = assembly.FieldsChecksum,
						Tiles = assembly.Tiles,
					};
				}
			}

			if (completed != null)
			{
				_serverInbox.Enqueue(completed);
			}
		}

		/// <summary>Apply queued server snapshots (bounded per update, main thread only).</summary>
		private void DrainServerSnapshots()
		{
			if (!_hasWorld)
			{
				return;
			}

			int applied = 0;
			while (applied < MaxServerSnapshotsAppliedPerUpdate && _serverInbox.TryDequeue(out ServerChunkSnapshot snapshot))
			{
				ApplyServerSnapshot(snapshot);
				applied++;
			}
		}

		private void ApplyServerSnapshot(ServerChunkSnapshot snapshot)
		{
			int chunkX = snapshot.ChunkTileX / ChunkSizeTiles;
			int chunkY = snapshot.ChunkTileY / ChunkSizeTiles;
			if (chunkX < 0 || chunkY < 0 || chunkX >= _chunksX || chunkY >= _chunksY)
			{
				return;
			}

			MapChunk chunk = _chunks[chunkY * _chunksX + chunkX];
			if (chunk.TileX != snapshot.ChunkTileX || chunk.TileY != snapshot.ChunkTileY
				|| chunk.WidthTiles != snapshot.Width || chunk.HeightTiles != snapshot.Height)
			{
				return;
			}

			if (chunk.Source == MapChunkSource.ClientLive && ComputeChecksum(chunk) == snapshot.FieldsChecksum)
			{
				return; // client tiles already match the snapshot exactly - keep the live texture
			}

			// Otherwise fall through and apply: for ClientLive this means the client
			// data is partial or stale compared with the server (hashes differ),
			// which is exactly the partially-synced case the snapshot must fix.

			if (chunk.Source == MapChunkSource.ServerSnapshot && snapshot.Sequence <= chunk.ServerSequence)
			{
				return; // stale or duplicate delivery
			}

			try
			{
				var pixels = new Color[snapshot.Width * snapshot.Height];
				for (int y = 0; y < snapshot.Height; y++)
				{
					for (int x = 0; x < snapshot.Width; x++)
					{
						pixels[y * snapshot.Width + x] = FieldTileColorizer.Resolve(
							snapshot.ChunkTileX + x, snapshot.ChunkTileY + y, snapshot.Tiles[y * snapshot.Width + x]);
					}
				}

				var newTexture = new Texture2D(Main.graphics.GraphicsDevice, snapshot.Width, snapshot.Height);
				try
				{
					newTexture.SetData(pixels);
				}
				catch
				{
					newTexture.Dispose();
					throw;
				}

				bool wasCounted = chunk.Texture != null || chunk.RenderFailed;
				chunk.Texture?.Dispose();
				chunk.Texture = newTexture;
				chunk.Source = MapChunkSource.ServerSnapshot;
				chunk.ServerSequence = snapshot.Sequence;
				chunk.RenderFailed = false;
				chunk.HasTileFraction = snapshot.SolidFraction;
				chunk.RenderedTimestamp = Stopwatch.GetTimestamp();
				// Baseline for promotion detection: checksum of the client's tile
				// data right now (still empty/partial). When real tiles sync in,
				// the checksum tracker sees this change and promotes the chunk.
				chunk.Checksum = ComputeChecksum(chunk);

				if (!wasCounted && _renderedCount < _chunks.Length)
				{
					_renderedCount++;
				}

				if (!_loggedFirstSnapshotApplied)
				{
					_loggedFirstSnapshotApplied = true;
					_logger?.Debug(
						$"Applied first server snapshot chunk ({snapshot.ChunkTileX}, {snapshot.ChunkTileY}) seq={snapshot.Sequence}.");
				}
			}
			catch (Exception ex)
			{
				_logger?.Error(
					$"Applying server snapshot for chunk ({snapshot.ChunkTileX}, {snapshot.ChunkTileY}) failed; dropping it: {ex}");
			}
		}

		/// <summary>
		/// Ask the server for snapshots of **all** chunks. Called on map open; a
		/// no-op in single-player. Density-based eligibility cannot distinguish a
		/// fully synced sparse chunk from a partially synced one, so completeness
		/// is decided by content hashes instead: the server skips chunks whose hash
		/// it already sent to this client unchanged, and the client keeps its live
		/// texture whenever its tile hash matches the snapshot's. The server queues
		/// the requested chunks nearest first (see ServerRevealSystem).
		/// </summary>
		internal void RequestServerReveal()
		{
			if (Main.netMode != NetmodeID.MultiplayerClient || !_hasWorld)
			{
				return;
			}

			// NOTE: Host & Play in this tModLoader version launches the server as a
			// separate process (Main.tServer), so requests must go over the network
			// like any remote client - there is no shared in-process queue to use.
			var needed = new List<short>(_chunks.Length);
			for (int i = 0; i < _chunks.Length; i++)
			{
				needed.Add((short)i);
			}

			if (needed.Count == 0)
			{
				return;
			}

			using ModPacket packet = ModLoader.GetMod("CalamityFullMap")?.GetPacket();
			if (packet == null)
			{
				return;
			}

			packet.Write(global::CalamityFullMap.CalamityFullMap.PacketRequestReveal);
			packet.Write(needed.Count);
			foreach (short index in needed)
			{
				packet.Write(index);
			}

			packet.Send();
			_logger?.Debug($"Requested all {needed.Count} chunks from the server for hash-verified reveal (server dedupes unchanged chunks).");
		}
	}
}
