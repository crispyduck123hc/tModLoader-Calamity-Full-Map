using System.IO;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Run-length encoding for <see cref="TileField"/> tile runs (Phase 5 strip
	/// packets). Terrain is mostly long runs of identical tiles, so a strip is
	/// typically a few KB. Wire format per run:
	/// [count:uint16][type:uint16][wall:uint16][frameX:int16][frameY:int16]
	/// [paint:uint8][wallPaint:uint8][liquidAmount:uint8][liquidType:uint8][flags:uint8]
	/// (flags bit0=tileInvisible, bit1=wallInvisible, bit2=hasTile). Runs are capped
	/// at ushort.MaxValue tiles. Pure stream-to-stream logic — no Terraria state —
	/// so it can be round-trip tested outside the game.
	/// </summary>
	internal static class TileFieldRleCodec
	{
		public static void Encode(BinaryWriter writer, TileField[] tiles, int start, int count)
		{
			int end = start + count;
			int runStart = start;

			for (int i = start + 1; i <= end; i++)
			{
				if (i == end || !tiles[i].EqualsFields(tiles[runStart]) || i - runStart >= ushort.MaxValue)
				{
					TileField runField = tiles[runStart];
					writer.Write((ushort)(i - runStart));
					writer.Write(runField.Type);
					writer.Write(runField.Wall);
					writer.Write(runField.FrameX);
					writer.Write(runField.FrameY);
					writer.Write(runField.Paint);
					writer.Write(runField.WallPaint);
					writer.Write(runField.LiquidAmount);
					writer.Write(runField.LiquidType);
					writer.Write((byte)((runField.TileInvisible ? 1 : 0) | (runField.WallInvisible ? 2 : 0) | (runField.HasTile ? 4 : 0)));
					runStart = i;
				}
			}
		}

		public static TileField[] Decode(BinaryReader reader, int expectedCount)
		{
			var tiles = new TileField[expectedCount];
			int filled = 0;

			while (filled < expectedCount)
			{
				int runCount = reader.ReadUInt16();
				var field = new TileField
				{
					Type = reader.ReadUInt16(),
					Wall = reader.ReadUInt16(),
					FrameX = reader.ReadInt16(),
					FrameY = reader.ReadInt16(),
					Paint = reader.ReadByte(),
					WallPaint = reader.ReadByte(),
					LiquidAmount = reader.ReadByte(),
					LiquidType = reader.ReadByte(),
				};

				byte flags = reader.ReadByte();
				field.TileInvisible = (flags & 1) != 0;
				field.WallInvisible = (flags & 2) != 0;
				field.HasTile = (flags & 4) != 0;

				for (int i = 0; i < runCount && filled < expectedCount; i++)
				{
					tiles[filled++] = field;
				}
			}

			return tiles;
		}
	}
}
