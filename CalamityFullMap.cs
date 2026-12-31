using System.IO;
using Microsoft.Xna.Framework.Input;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using CalamityFullMap.Map;
using CalamityFullMap.Systems;

namespace CalamityFullMap
{
	// Please read https://github.com/tModLoader/tModLoader/wiki/Basic-tModLoader-Modding-Guide#mod-skeleton-contents for more information about the various files in a mod.
	//
	// NAMES FROZEN for Steam Workshop release: the internal name "CalamityFullMap"
	// (this class/namespace, the .csproj and folder name, and the
	// en-US_Mods.CalamityFullMap localisation prefix) must never change after
	// publishing, or Workshop updates and saved config/data associations break.
	// The displayed title in build.txt ("Full Map Reveal (Compatible with
	// Calamity)") is the Workshop-facing name and is likewise final for 0.1.
	public class CalamityFullMap : Mod
	{
		// Phase 5 server-assisted reveal packet types (see Systems/ServerRevealSystem.cs).
		internal const byte PacketRequestReveal = 1;
		internal const byte PacketRevealStrip = 2;

		private bool _loggedFirstRevealStrip;

		/// <summary>
		/// The user-rebindable key that toggles the map. Registered once in <see cref="Load"/>
		/// and checked every update by <c>Systems.MapToggleSystem</c>. Later phases reuse
		/// this same bind, so the key assignment users choose now carries over unchanged.
		/// </summary>
		public static ModKeybind ToggleMapKey { get; private set; }

		public override void Load()
		{
			// Default is the Z key, deliberately NOT M:
			// M is the built-in fullscreen-map key, and binding both to M would make the
			// game and this mod toggle the map twice in the same update, cancelling out.
			// Users can change this at any time in Settings > Keybinds; the new choice is
			// remembered by tModLoader. Avoid reassigning it to the same key as the
			// built-in fullscreen map for the reason above.
			ToggleMapKey = KeybindLoader.RegisterKeybind(this, "ShowFullWorldMap", Keys.Z);
		}

		/// <summary>
		/// Phase 5 packets. RequestReveal travels client → server; RevealStrip travels
		/// server → one client. Binary layouts must match the writers exactly:
		/// RequestReveal: [count:int32][chunk indices:int16 each]
		/// RevealStrip: [sequence:int64][fieldsChecksum:uint64][chunkTileX:int32][chunkTileY:int32][width:int16]
		///   [height:int16][solidFraction:float][rowStart:int16][rowCount:int16]
		///   then RLE runs until rowCount*width tiles are filled, each run:
		///   [count:uint16][type:uint16][wall:uint16][frameX:int16][frameY:int16]
		///   [paint:uint8][wallPaint:uint8][liquidAmount:uint8][liquidType:uint8][flags:uint8]
		///   (flags bit0=tileInvisible, bit1=wallInvisible, bit2=hasTile)
		/// </summary>
		public override void HandlePacket(BinaryReader reader, int whoAmI)
		{
			byte packetType = reader.ReadByte();

			if (packetType == PacketRequestReveal)
			{
				int count = reader.ReadInt32();
				var indices = new int[count];
				for (int i = 0; i < count; i++)
				{
					indices[i] = reader.ReadInt16();
				}

				Logger.Debug(
					$"Server reveal request packet received from client {whoAmI} " +
					$"({count} chunks, netMode={Main.netMode}, isListening={Netplay.IsListening}).");

				if (Netplay.IsListening || Main.netMode == NetmodeID.Server)
				{
					ModContent.GetInstance<ServerRevealSystem>()?.EnqueueRequest(whoAmI, indices);
				}
				else
				{
					Logger.Warn(
						$"Server reveal request from client {whoAmI} arrived but this process is not a listening server " +
						$"(netMode={Main.netMode}); dropping it.");
				}

				return;
			}

			if (packetType == PacketRevealStrip)
			{
				long sequence = reader.ReadInt64();
				ulong fieldsChecksum = reader.ReadUInt64();
				int chunkTileX = reader.ReadInt32();
				int chunkTileY = reader.ReadInt32();
				int width = reader.ReadInt16();
				int height = reader.ReadInt16();
				float solidFraction = reader.ReadSingle();
				int rowStart = reader.ReadInt16();
				int rowCount = reader.ReadInt16();

				TileField[] stripTiles = TileFieldRleCodec.Decode(reader, rowCount * width);

				if (!_loggedFirstRevealStrip)
				{
					_loggedFirstRevealStrip = true;
					Logger.Debug(
						$"Received first server reveal strip packet (whoAmI={whoAmI}, netMode={Main.netMode}, " +
						$"chunk=({chunkTileX},{chunkTileY}), rows {rowStart}..{rowStart + rowCount - 1}).");
				}

				ModContent.GetInstance<MapUISystem>()?.Cache?.EnqueueServerStrip(
					sequence, fieldsChecksum, chunkTileX, chunkTileY, width, height, solidFraction, rowStart, rowCount, stripTiles);
			}
		}

		public override void Unload()
		{
			// Static references must be released on unload, or they leak across
			// "Build + Reload" cycles and refer to the previous load of the mod.
			ToggleMapKey = null;
		}
	}
}
