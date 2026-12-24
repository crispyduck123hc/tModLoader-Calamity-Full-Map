using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.GameContent;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.Localization;
using ReLogic.Graphics;
using Terraria.ModLoader;
using Terraria.UI;
using CalamityFullMap.Map;
using CalamityFullMap.Systems;

namespace CalamityFullMap.UI
{
	/// <summary>
	/// Custom map screen (Phases 1–2): pan/zoom, a player marker, a hovered-tile
	/// coordinate readout, and the rendered world image.
	///
	/// The world image itself comes from <see cref="WorldMapCache"/> (Phase 2): cached
	/// per-tile chunk images covering **every** tile, explored or not. This screen
	/// draws a simple placeholder (bordered rectangle with a coarse grid) underneath
	/// while chunks are still rendering; each finished chunk draws over it. The camera
	/// model here (top-left tile plus zoom) is the same one the cache draws through.
	///
	/// Camera model: <c>_topLeftTile</c> is the world tile shown at the screen's
	/// top-left corner, and <c>_zoom</c> is screen pixels per tile. Conversion:
	/// screen = (tile - topLeft) * zoom, tile = topLeft + screen / zoom.
	///
	/// Pause decision (Phase 1 requirement): opening this screen does **not** pause
	/// the game. This matches the built-in fullscreen map, and a single client cannot
	/// pause a multiplayer world anyway. The world keeps running (and the player can
	/// still be harmed) while the map is open, exactly as with the built-in map.
	/// </summary>
	public class FullWorldMapUIState : UIState
	{
		private const float MinZoomRelativeToFit = 0.5f;
		private const float MaxZoomPixelsPerTile = 32f;
		private const float WheelZoomStep = 1.15f;
		private const int PlaceholderGridStepTiles = 200;

		private Vector2 _topLeftTile;
		private float _zoom = 1f;
		private bool _viewInitialized;

		private bool _dragging;
		private bool _dragMouseWasDown;
		private Vector2 _dragStartMouse;
		private Vector2 _dragStartTopLeft;

		private bool _loggedMarkerOnce;
		private int _worldId = int.MinValue;
		private int _worldTilesX;
		private int _worldTilesY;

		public override void OnInitialize()
		{
			Width.Set(0f, 1f);
			Height.Set(0f, 1f);
			Left.Set(0f, 0f);
			Top.Set(0f, 0f);
		}

		/// <summary>
		/// Refit the whole world to the screen and centre the view on the player
		/// (clamped to the world edges). Called every time the map is opened.
		/// </summary>
		public void ResetViewToFitPlayer()
		{
			_viewInitialized = false;
			_dragging = false;
			EnsureViewInitialized();
		}

		public override void Update(GameTime gameTime)
		{
			base.Update(gameTime);

			Player player = Main.LocalPlayer;

			// Close automatically when the situation the map belongs to ends:
			// leaving the world, dying, opening another major menu, opening chat,
			// or the built-in map being opened over this one.
			if (!IsStillInWorld(player))
			{
				MapPresenter.CloseFromAutoCondition();
				return;
			}

			// The inventory is never open at the same time as this screen. Esc is handled
			// below (it closes the map); anything else that opens the inventory while
			// the map is open is undone here, every update, for as long as it is open.
			if (Main.playerInventory)
			{
				Main.playerInventory = false;
				player.releaseInventory = false;
			}

			// Esc / inventory key: close this map instead of opening the inventory
			// (the same behaviour as the built-in fullscreen map).
			if (PlayerInput.Triggers.JustPressed.Inventory)
			{
				MapPresenter.Close();
				Main.playerInventory = false;
				player.releaseInventory = false;
				return;
			}

			EnsureViewInitialized();

			// Stop item use / attacks going through the map while it is open.
			player.mouseInterface = true;

			HandleWheelZoom();
			HandleDragPan();
			HandleKeyboardPan(gameTime);
			ClampCamera();
		}

		public override void Draw(SpriteBatch spriteBatch)
		{
			base.Draw(spriteBatch);

			if (!MapPresenter.IsOpen || Main.gameMenu)
			{
				return;
			}

			Vector2 viewSize = ViewportSize;
			if (viewSize.X <= 0f || viewSize.Y <= 0f || Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
			{
				return;
			}

			EnsureViewInitialized();

			// Screen background.
			DrawFilledRect(spriteBatch, new Rectangle(0, 0, (int)viewSize.X, (int)viewSize.Y), new Color(8, 10, 16, 242));

			// Placeholder world area underneath, then the rendered tile chunks over it
			// (unrendered chunks draw as placeholders inside the cache, so progress
			// shows as solid regions replacing the grid).
			Rectangle worldRect = WorldScreenRect();
			DrawFilledRect(spriteBatch, worldRect, new Color(38, 46, 58, 255));
			DrawPlaceholderGrid(spriteBatch, worldRect);
			ModContent.GetInstance<MapUISystem>()?.Cache?.DrawVisibleChunks(spriteBatch, _topLeftTile, _zoom, viewSize);
			DrawBorder(spriteBatch, worldRect, Color.White, 2);

			Player player = Main.LocalPlayer;
			if (player != null)
			{
				DrawPlayerMarker(spriteBatch, player);
			}

			DrawText(spriteBatch);
		}

		private bool IsStillInWorld(Player player)
		{
			if (Main.netMode == NetmodeID.Server || Main.gameMenu)
			{
				return false;
			}

			if (player == null || !player.active || player.dead)
			{
				return false;
			}

			if (Main.ingameOptionsWindow || Main.InGameUI.CurrentState != null)
			{
				return false;
			}

			if (Main.drawingPlayerChat)
			{
				return false;
			}

			// The built-in fullscreen map was opened over this screen (e.g. its key).
			if (Main.mapFullscreen)
			{
				return false;
			}

			return true;
		}

		private Vector2 ViewportSize
		{
			get
			{
				CalculatedStyle dimensions = GetDimensions();
				float width = dimensions.Width > 0f ? dimensions.Width : Main.screenWidth / Main.UIScale;
				float height = dimensions.Height > 0f ? dimensions.Height : Main.screenHeight / Main.UIScale;
				return new Vector2(width, height);
			}
		}

		private float FitZoom()
		{
			Vector2 viewSize = ViewportSize;
			if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0 || viewSize.X <= 0f || viewSize.Y <= 0f)
			{
				return 1f;
			}

			return MathHelper.Min(viewSize.X / Main.maxTilesX, viewSize.Y / Main.maxTilesY);
		}

		private void EnsureViewInitialized()
		{
			if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0)
			{
				return;
			}

			// A different world or subworld than the one this view was set up for:
			// refit around the player instead of keeping a stale camera.
			bool worldChanged = Main.worldID != _worldId
				|| Main.maxTilesX != _worldTilesX
				|| Main.maxTilesY != _worldTilesY;

			if (_viewInitialized && !worldChanged)
			{
				return;
			}

			_worldId = Main.worldID;
			_worldTilesX = Main.maxTilesX;
			_worldTilesY = Main.maxTilesY;

			_zoom = FitZoom();

			Player player = Main.LocalPlayer;
			if (player == null)
			{
				_topLeftTile = Vector2.Zero;
			}
			else
			{
				Vector2 viewTiles = ViewportSize / _zoom;
				_topLeftTile = PlayerTilePosition(player) - viewTiles / 2f;
			}

			ClampCamera();
			_viewInitialized = true;
		}

		private void ClampCamera()
		{
			if (Main.maxTilesX <= 0 || Main.maxTilesY <= 0 || _zoom <= 0f)
			{
				return;
			}

			Vector2 viewTiles = ViewportSize / _zoom;

			// If the view is larger than the world on an axis, centre the world there.
			_topLeftTile.X = viewTiles.X >= Main.maxTilesX
				? (Main.maxTilesX - viewTiles.X) / 2f
				: MathHelper.Clamp(_topLeftTile.X, 0f, Main.maxTilesX - viewTiles.X);

			_topLeftTile.Y = viewTiles.Y >= Main.maxTilesY
				? (Main.maxTilesY - viewTiles.Y) / 2f
				: MathHelper.Clamp(_topLeftTile.Y, 0f, Main.maxTilesY - viewTiles.Y);
		}

		private Vector2 ScreenToWorldTile(Vector2 screenPosition)
		{
			return _topLeftTile + screenPosition / _zoom;
		}

		private Vector2 WorldTileToScreen(Vector2 tilePosition)
		{
			return (tilePosition - _topLeftTile) * _zoom;
		}

		private Rectangle WorldScreenRect()
		{
			Vector2 topLeft = WorldTileToScreen(Vector2.Zero);
			Vector2 bottomRight = WorldTileToScreen(new Vector2(Main.maxTilesX, Main.maxTilesY));
			int left = (int)System.Math.Round(topLeft.X);
			int top = (int)System.Math.Round(topLeft.Y);
			int right = (int)System.Math.Round(bottomRight.X);
			int bottom = (int)System.Math.Round(bottomRight.Y);
			return new Rectangle(left, top, right - left, bottom - top);
		}

		private static Vector2 PlayerTilePosition(Player player)
		{
			return new Vector2(player.Center.X / 16f, player.Center.Y / 16f);
		}

		private void HandleWheelZoom()
		{
			int wheel = PlayerInput.ScrollWheelDeltaForUI;
			if (wheel == 0)
			{
				return;
			}

			float factor = wheel > 0 ? WheelZoomStep : 1f / WheelZoomStep;
			float minZoom = FitZoom() * MinZoomRelativeToFit;
			float newZoom = MathHelper.Clamp(_zoom * factor, minZoom, MaxZoomPixelsPerTile);
			if (newZoom == _zoom)
			{
				return;
			}

			// Keep the world point under the cursor stationary while zooming.
			Vector2 mouse = Main.MouseScreen;
			Vector2 worldBefore = ScreenToWorldTile(mouse);
			_zoom = newZoom;
			Vector2 worldAfter = ScreenToWorldTile(mouse);
			_topLeftTile += worldBefore - worldAfter;
		}

		private void HandleDragPan()
		{
			bool mouseDown = (Main.mouseLeft || Main.mouseMiddle) && Main.hasFocus;

			if (mouseDown && !_dragMouseWasDown && !_dragging)
			{
				_dragging = true;
				_dragStartMouse = Main.MouseScreen;
				_dragStartTopLeft = _topLeftTile;
			}

			if (_dragging)
			{
				if (mouseDown)
				{
					_topLeftTile = _dragStartTopLeft - (Main.MouseScreen - _dragStartMouse) / _zoom;
				}
				else
				{
					_dragging = false;
				}
			}

			_dragMouseWasDown = mouseDown;
		}

		private void HandleKeyboardPan(GameTime gameTime)
		{
			// Up/Down/Left/Right triggers cover the arrow keys, the movement keys,
			// and the gamepad D-pad, so all of them pan the map while it is open.
			TriggersSet triggers = PlayerInput.Triggers.Current;
			Vector2 direction = new Vector2(
				(triggers.Right ? 1f : 0f) - (triggers.Left ? 1f : 0f),
				(triggers.Down ? 1f : 0f) - (triggers.Up ? 1f : 0f));

			if (direction == Vector2.Zero)
			{
				return;
			}

			// Normalise before calling Length: comparing a Vector2 with Vector2.Zero
			// above is fine, but a diagonal direction must not move faster than a
			// straight one.
			if (direction.LengthSquared() > 1f)
			{
				direction.Normalize();
			}

			float seconds = (float)gameTime.ElapsedGameTime.TotalSeconds;
			if (seconds <= 0f)
			{
				seconds = 1f / 60f;
			}

			Vector2 viewTiles = ViewportSize / _zoom;
			float speedTilesPerSecond = System.Math.Max(viewTiles.X, viewTiles.Y) * 0.9f;
			_topLeftTile += direction * speedTilesPerSecond * seconds;
		}

		private void DrawPlaceholderGrid(SpriteBatch spriteBatch, Rectangle worldRect)
		{
			Color lineColor = new Color(255, 255, 255, 28);

			for (int tileX = PlaceholderGridStepTiles; tileX < Main.maxTilesX; tileX += PlaceholderGridStepTiles)
			{
				int screenX = (int)System.Math.Round(WorldTileToScreen(new Vector2(tileX, 0f)).X);
				if (screenX >= worldRect.Left && screenX < worldRect.Right)
				{
					DrawFilledRect(spriteBatch, new Rectangle(screenX, worldRect.Top, 1, worldRect.Height), lineColor);
				}
			}

			for (int tileY = PlaceholderGridStepTiles; tileY < Main.maxTilesY; tileY += PlaceholderGridStepTiles)
			{
				int screenY = (int)System.Math.Round(WorldTileToScreen(new Vector2(0f, tileY)).Y);
				if (screenY >= worldRect.Top && screenY < worldRect.Bottom)
				{
					DrawFilledRect(spriteBatch, new Rectangle(worldRect.Left, screenY, worldRect.Width, 1), lineColor);
				}
			}
		}

		private void DrawPlayerMarker(SpriteBatch spriteBatch, Player player)
		{
			// Deliberately unobtrusive: a small axis-aligned square dot (white with a
			// red centre), sized relative to the current zoom so it never becomes a
			// large shape pointing at the player. No label — the exact player tile is
			// shown in the bottom-left text instead.
			Vector2 screenPosition = WorldTileToScreen(PlayerTilePosition(player));
			int outerSize = (int)System.Math.Clamp(_zoom * 2f, 4f, 10f);

			if (!_loggedMarkerOnce)
			{
				_loggedMarkerOnce = true;
				ModLoader.GetMod("CalamityFullMap")?.Logger.Debug(
					$"Player marker drawn once: screenPos={screenPosition}, zoom={_zoom:F3}, outerSize={outerSize}px (axis-aligned square, no rotation).");
			}
			int innerSize = System.Math.Max(2, outerSize / 2);

			DrawFilledRect(
				spriteBatch,
				new Rectangle((int)screenPosition.X - outerSize / 2, (int)screenPosition.Y - outerSize / 2, outerSize, outerSize),
				Color.White);
			DrawFilledRect(
				spriteBatch,
				new Rectangle((int)screenPosition.X - innerSize / 2, (int)screenPosition.Y - innerSize / 2, innerSize, innerSize),
				Color.Red);
		}

		private void DrawText(SpriteBatch spriteBatch)
		{
			DrawString(spriteBatch, Language.GetTextValue("Mods.CalamityFullMap.UI.Title"), new Vector2(16f, 14f), Color.White);
			DrawString(spriteBatch, Language.GetTextValue("Mods.CalamityFullMap.UI.PlaceholderNote"), new Vector2(16f, 38f), Color.LightGray);
			DrawString(spriteBatch, Language.GetTextValue("Mods.CalamityFullMap.UI.ControlsHint"), new Vector2(16f, 62f), Color.Gray);

			WorldMapCache cache = ModContent.GetInstance<MapUISystem>()?.Cache;
			if (cache != null && !cache.IsComplete)
			{
				int percent = (int)(cache.RenderProgress * 100f);
				DrawString(spriteBatch, Language.GetTextValue("Mods.CalamityFullMap.UI.RenderingMap", percent), new Vector2(16f, 86f), Color.LightGray);
			}

			Player player = Main.LocalPlayer;
			if (player != null)
			{
				Vector2 playerTile = PlayerTilePosition(player);
				DrawString(
					spriteBatch,
					Language.GetTextValue("Mods.CalamityFullMap.UI.CoordinatesPlayer", (int)playerTile.X, (int)playerTile.Y),
					new Vector2(16f, ViewportSize.Y - 48f),
					Color.White);
			}

			Vector2 hoveredTile = ScreenToWorldTile(Main.MouseScreen);
			DrawString(
				spriteBatch,
				Language.GetTextValue("Mods.CalamityFullMap.UI.CoordinatesHover", (int)hoveredTile.X, (int)hoveredTile.Y),
				new Vector2(16f, ViewportSize.Y - 24f),
				Color.White);
		}

		// FontAssets.MouseText is a ReLogic DynamicSpriteFont, which is drawn through
		// its extension-methods helper rather than SpriteBatch.DrawString.
		private static void DrawString(SpriteBatch spriteBatch, string text, Vector2 position, Color color)
		{
			DynamicSpriteFontExtensionMethods.DrawString(
				spriteBatch,
				FontAssets.MouseText.Value,
				text,
				position,
				color,
				0f,
				Vector2.Zero,
				Vector2.One,
				SpriteEffects.None,
				0f);
		}

		private static void DrawFilledRect(SpriteBatch spriteBatch, Rectangle rect, Color color)
		{
			if (rect.Width <= 0 || rect.Height <= 0)
			{
				return;
			}

			spriteBatch.Draw(TextureAssets.MagicPixel.Value, rect, color);
		}

		private static void DrawBorder(SpriteBatch spriteBatch, Rectangle rect, Color color, int thickness)
		{
			if (rect.Width <= 0 || rect.Height <= 0)
			{
				return;
			}

			DrawFilledRect(spriteBatch, new Rectangle(rect.Left, rect.Top, rect.Width, thickness), color);
			DrawFilledRect(spriteBatch, new Rectangle(rect.Left, rect.Bottom - thickness, rect.Width, thickness), color);
			DrawFilledRect(spriteBatch, new Rectangle(rect.Left, rect.Top, thickness, rect.Height), color);
			DrawFilledRect(spriteBatch, new Rectangle(rect.Right - thickness, rect.Top, thickness, rect.Height), color);
		}
	}
}
