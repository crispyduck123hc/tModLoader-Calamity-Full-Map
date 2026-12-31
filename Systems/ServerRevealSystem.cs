using System;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using CalamityFullMap.Map;

namespace CalamityFullMap.Systems
{
	/// <summary>
	/// Phase 5 server-assisted reveal, server side.
	///
	/// Runs only in server context (`Main.netMode == NetmodeID.Server`): in a
	/// dedicated-server process that is the whole process; in Host & Play it is
	/// the server thread sharing the process. The client copy of the world only
	/// contains sections synced around players, so distant chunks would otherwise
	/// render as empty-tile colours forever. This system:
	///
	/// 1. Receives a client's request listing the chunk indices it is missing
	///    (sent by `WorldMapCache.RequestServerReveal` when the map is opened).
	/// 2. Queues those chunks nearest-first and, a bounded slice per server tick,
	///    copies tile fields from the server's authoritative `Main.tile` on this
	///    server thread. (No colours are computed here: the dedicated server never
	///    builds the map palette, so colourisation happens on the client from the
	///    received fields - see FieldTileColorizer.)
	/// 3. Sends each chunk back as RLE-compressed field strips (8 tile-rows per
	///    packet). Fields are peer-stable ids/values, so no palette translation
	///    between peers is needed.
	///
	/// Threading: all world reads happen here on the server thread, in small
	/// time-budgeted slices from `PostUpdatePlayers`. Nothing here creates
	/// textures (graphics is main-thread-only and this may not be that thread).
	/// The client merges snapshots by source state (see ServerSnapshotInbox.cs):
	/// server data fills empty/unknown chunks and yields to live client data.
	///
	/// Consent/scope: this only runs when the mod is installed and enabled on the
	/// server — which multiplayer already requires of every participant — and it
	/// only sends chunks a client explicitly requested.
	/// </summary>
	public class ServerRevealSystem : ModSystem
	{
		private const double BudgetMillisecondsPerTick = 3.0;
		private const int StripRows = 8;
		private const int ChunkSizeTiles = 256;

		private sealed class ClientRevealState
		{
			public List<int> Queue = new();
			public int Index;
			public readonly Dictionary<int, long> Sequences = new();
			public readonly Dictionary<int, ulong> SentHashes = new(); // last fields-hash sent per chunk (dedupe)
			public bool LoggedFirstSend;
		}

		private bool _loggedServerContextActive;
		private readonly HashSet<string> _seenHookContexts = new();
		private readonly Dictionary<string, float> _hookCornerSolidFraction = new();
		private long _lastProcessTimestamp;

		private readonly Dictionary<int, ClientRevealState> _clients = new();
		private readonly object _clientsLock = new();
		// NOTE: no colouriser lives here. The dedicated server never builds the map
		// palette (MapHelper.Initialize and mod map-entry setup both skip when
		// dedServ), so colours cannot be computed server-side. This system sends
		// raw tile fields; the client colourises them (see FieldTileColorizer).

		// Captured on the first client-context PostUpdatePlayers call (netMode ==
		// MultiplayerClient only ever runs on the client's main thread). Used to
		// recognise the server thread in Host & Play, where PostUpdatePlayers also
		// runs on the server thread but the shared static netMode may still read as
		// client depending on update interleaving. In a dedicated-server process
		// netMode is Server throughout and this capture never happens/needs to.
		private int _mainThreadId;

		private bool IsServerContext(string hookName)
		{
			if (Main.netMode == NetmodeID.Server)
			{
				return true;
			}

			if (Main.netMode == NetmodeID.MultiplayerClient)
			{
				if (_mainThreadId == 0)
				{
					_mainThreadId = Environment.CurrentManagedThreadId;
				}

				if (Netplay.IsListening && Environment.CurrentManagedThreadId != _mainThreadId)
				{
					return true;
				}

				// Host & Play fallback, discovered empirically: every ModSystem hook
				// runs on the main thread with netMode == MultiplayerClient, yet during
				// certain frame sections the tile storage visible to that hook is the
				// server's. Detect that directly: if this hook previously sampled the
				// bottom-left world corner as mostly solid, it is looking at server
				// tiles (the client copy has that corner empty), so trust it.
				return Netplay.IsListening
					&& !Main.dedServ
					&& _hookCornerSolidFraction.TryGetValue(hookName, out float cornerSolid)
					&& cornerSolid > 0.5f;
			}

			return false;
		}

		/// <summary>
		/// Diagnostic probe: share of solid tiles in the bottom-left 256×256 corner
		/// area as seen from this hook right now. A complete world is mostly solid
		/// down there (hell/ash/stone); a client copy that never synced that section
		/// reads 0%. Sampled once per hook on first observation.
		/// </summary>
		internal static float SampleBottomCornerSolidFraction()
		{
			if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
			{
				return 0f;
			}

			int width = Math.Min(ChunkSizeTiles, Main.maxTilesX);
			int height = Math.Min(ChunkSizeTiles, Main.maxTilesY);
			int startY = Main.maxTilesY - height;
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

		/// <summary>
		/// Called once by each simulation-hook probe (see ServerTileProbe.cs). Samples
		/// the bottom-corner solid fraction as seen from that hook, logs it once, and
		/// if it indicates server tiles, drives queue processing from here.
		/// </summary>
		internal void ProcessFromProbe(string probeName)
		{
			float cornerSolid = SampleBottomCornerSolidFraction();

			lock (_clientsLock)
			{
				_seenHookContexts.Add(probeName + "|probe");
				_hookCornerSolidFraction[probeName] = cornerSolid;
			}

			// Callers (the probe classes) rate-limit to ~10s and stop mattering once a
			// probe sees server tiles, so logging every call here stays bounded.
			Mod.Logger.Debug(
				$"Server reveal probe {probeName}: bottomCornerSolid={cornerSolid:P0} " +
				$"(netMode={Main.netMode}, thread={Environment.CurrentManagedThreadId}, isListening={Netplay.IsListening}).");

			TryProcessServerWork(probeName);
		}

		public override void PostUpdatePlayers()
		{
			TryProcessServerWork(nameof(PostUpdatePlayers));
		}

		public override void PreUpdateEntities()
		{
			TryProcessServerWork(nameof(PreUpdateEntities));
		}

		public override void PostUpdateEverything()
		{
			TryProcessServerWork(nameof(PostUpdateEverything));
		}

		/// <summary>
		/// Drive queue processing from whichever hook actually executes in server
		/// context. In Host & Play that turned out not to be PostUpdatePlayers with
		/// netMode == Server (observed: requests queue but production never starts),
		/// so several documented both-context hooks are tried, throttled to at most
		/// one processing pass per ~8 ms, and each distinct (hook, netMode, thread)
		/// combination is logged once so the next log shows which contexts exist.
		/// </summary>
		private void TryProcessServerWork(string hookName)
		{
			string contextKey = $"{hookName}|netMode={Main.netMode}|thread={Environment.CurrentManagedThreadId}|isListening={Netplay.IsListening}";
			bool firstSeen;
			lock (_clientsLock)
			{
				firstSeen = _seenHookContexts.Add(contextKey);
			}

			if (firstSeen && Netplay.IsListening)
			{
				float cornerSolid = SampleBottomCornerSolidFraction();
				lock (_clientsLock)
				{
					_hookCornerSolidFraction[hookName] = cornerSolid;
				}

				Mod.Logger.Debug(
					$"Server reveal hook context observed: {contextKey}, dedServ={Main.dedServ}, bottomCornerSolid={cornerSolid:P0}.");
			}

			if (!IsServerContext(hookName))
			{
				return;
			}

			long now = Stopwatch.GetTimestamp();
			if (_lastProcessTimestamp != 0 && now - _lastProcessTimestamp < Stopwatch.Frequency / 120)
			{
				return;
			}

			_lastProcessTimestamp = now;

			if (!_loggedServerContextActive)
			{
				_loggedServerContextActive = true;
				Mod.Logger.Debug(
					$"Server reveal: server context active via {hookName} (netMode={Main.netMode}, thread={Environment.CurrentManagedThreadId}, isListening={Netplay.IsListening}, dedServ={Main.dedServ}).");
			}

			ProcessServerWork();
		}

		public override void OnWorldUnload()
		{
			lock (_clientsLock)
			{
				_clients.Clear();
			}
		}

		/// <summary>Called from `CalamityFullMap.HandlePacket` on the server context when a client requests missing chunks.</summary>
		internal void EnqueueRequest(int whoAmI, int[] chunkIndices)
		{
			if (!Netplay.IsListening && Main.netMode != NetmodeID.Server)
			{
				Mod.Logger.Warn(
					$"Server reveal request from client {whoAmI} dropped in EnqueueRequest: not a listening server " +
					$"(netMode={Main.netMode}, isListening={Netplay.IsListening}).");
				return;
			}

			if (chunkIndices.Length == 0)
			{
				return;
			}

			int chunksX = (Main.maxTilesX + ChunkSizeTiles - 1) / ChunkSizeTiles;
			int chunksY = (Main.maxTilesY + ChunkSizeTiles - 1) / ChunkSizeTiles;

			Player player = whoAmI >= 0 && whoAmI < Main.maxPlayers ? Main.player[whoAmI] : null;
			Vector2 focusTile = player != null && player.active
				? new Vector2(player.Center.X / 16f, player.Center.Y / 16f)
				: new Vector2(Main.maxTilesX / 2f, Main.maxTilesY / 2f);

			var sorted = new List<int>(chunkIndices);
			sorted.Sort((a, b) =>
			{
				Vector2 centreA = ChunkCentre(a, chunksX);
				Vector2 centreB = ChunkCentre(b, chunksX);
				return Vector2.DistanceSquared(centreA, focusTile)
					.CompareTo(Vector2.DistanceSquared(centreB, focusTile));
			});

			lock (_clientsLock)
			{
				if (!_clients.TryGetValue(whoAmI, out ClientRevealState state))
				{
					state = new ClientRevealState();
					_clients[whoAmI] = state;
				}

				state.Queue = sorted;
				state.Index = 0;
			}

			Mod.Logger.Info(
				$"Server reveal: client {whoAmI} requested {sorted.Count} missing chunks; sending nearest first.");
		}

		private static Vector2 ChunkCentre(int chunkIndex, int chunksX)
		{
			int chunkX = chunkIndex % chunksX;
			int chunkY = chunkIndex / chunksX;
			return new Vector2(chunkX * ChunkSizeTiles + ChunkSizeTiles / 2f, chunkY * ChunkSizeTiles + ChunkSizeTiles / 2f);
		}

		private void ProcessServerWork()
		{
			long deadline = Stopwatch.GetTimestamp() + (long)(BudgetMillisecondsPerTick / 1000.0 * Stopwatch.Frequency);

			List<KeyValuePair<int, ClientRevealState>> clientsSnapshot;
			lock (_clientsLock)
			{
				clientsSnapshot = new List<KeyValuePair<int, ClientRevealState>>(_clients);
			}

			foreach (KeyValuePair<int, ClientRevealState> entry in clientsSnapshot)
			{
				int whoAmI = entry.Key;
				ClientRevealState state = entry.Value;

				while (true)
				{
					int chunkIndex;

					lock (_clientsLock)
					{
						if (state.Index >= state.Queue.Count)
						{
							_clients.Remove(whoAmI);
							break;
						}

						chunkIndex = state.Queue[state.Index++];
					}

					try
					{
						bool sent = SendChunk(whoAmI, chunkIndex, state);

						if (sent && !state.LoggedFirstSend)
						{
							state.LoggedFirstSend = true;
							Mod.Logger.Debug($"Server reveal: first chunk sent successfully to client {whoAmI}.");
						}
					}
					catch (Exception ex)
					{
						Mod.Logger.Error(
							$"Server reveal: sending chunk {chunkIndex} to client {whoAmI} failed; skipping it this round: {ex}");
					}

					if (Stopwatch.GetTimestamp() >= deadline)
					{
						break;
					}
				}

				if (Stopwatch.GetTimestamp() >= deadline)
				{
					break;
				}
			}
		}

		/// <summary>Returns true if the chunk was actually sent (false when deduped as unchanged for this client).</summary>
		private bool SendChunk(int whoAmI, int chunkIndex, ClientRevealState state)
		{
			int chunksX = (Main.maxTilesX + ChunkSizeTiles - 1) / ChunkSizeTiles;
			int chunkX = chunkIndex % chunksX;
			int chunkY = chunkIndex / chunksX;
			int tileX = chunkX * ChunkSizeTiles;
			int tileY = chunkY * ChunkSizeTiles;
			int width = Math.Min(ChunkSizeTiles, Main.maxTilesX - tileX);
			int height = Math.Min(ChunkSizeTiles, Main.maxTilesY - tileY);

			var fields = new TileField[width * height];
			int solidCount = 0;

			for (int y = 0; y < height; y++)
			{
				for (int x = 0; x < width; x++)
				{
					TileField field = TileField.FromTile(Main.tile[tileX + x, tileY + y]);
					if (field.HasTile)
					{
						solidCount++;
					}

					fields[y * width + x] = field;
				}
			}

			float solidFraction = (float)solidCount / (width * height);
			ulong fieldsChecksum = TileFieldRleCodec.ComputeFieldsChecksum(fields);
			long sequence;

			lock (_clientsLock)
			{
				if (state.SentHashes.TryGetValue(chunkIndex, out ulong previouslySentHash) && previouslySentHash == fieldsChecksum)
				{
					return false; // unchanged since last send to this client
				}

				state.SentHashes[chunkIndex] = fieldsChecksum;
				state.Sequences.TryGetValue(chunkIndex, out long previousSequence);
				sequence = previousSequence + 1;
				state.Sequences[chunkIndex] = sequence;
			}

			for (int rowStart = 0; rowStart < height; rowStart += StripRows)
			{
				int rowCount = Math.Min(StripRows, height - rowStart);

				using ModPacket packet = Mod.GetPacket();
				packet.Write(global::CalamityFullMap.CalamityFullMap.PacketRevealStrip);
				packet.Write(sequence);
				packet.Write(fieldsChecksum);
				packet.Write(tileX);
				packet.Write(tileY);
				packet.Write((short)width);
				packet.Write((short)height);
				packet.Write(solidFraction);
				packet.Write((short)rowStart);
				packet.Write((short)rowCount);

				// RLE-compressed fields (see TileFieldRleCodec): terrain is mostly long
				// runs of identical tiles, so strips are typically a few KB; worst
				// case (every tile different) is 2048 * 14 bytes ~= 28 KB per packet.
				TileFieldRleCodec.Encode(packet, fields, rowStart * width, rowCount * width);

				packet.Send(whoAmI, -1);
			}

			return true;
		}
	}
}
