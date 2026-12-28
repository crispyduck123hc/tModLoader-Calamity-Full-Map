using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Partial of <see cref="WorldMapCache"/>: drawing the rendered chunk textures
	/// (and placeholders for not-yet-rendered chunks) through the screen's camera.
	/// Draw-only: this part never creates or disposes textures. See
	/// WorldMapCache.cs for the shared state and lifecycle.
	/// </summary>
	public partial class WorldMapCache
	{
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
					MapChunk chunk = _chunks[chunkY * _chunksX + chunkX];
					Vector2 screenTopLeft = (new Vector2(chunk.TileX, chunk.TileY) - topLeftTile) * zoom;

					if (chunk.Texture != null && !chunk.Texture.IsDisposed)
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
	}
}
