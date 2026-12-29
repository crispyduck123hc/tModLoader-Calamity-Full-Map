using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;
using Terraria.UI;
using CalamityFullMap.Map;
using CalamityFullMap.UI;

namespace CalamityFullMap.Systems
{
	/// <summary>
	/// Owns the custom map screen: creates the single <see cref="FullWorldMapUIState"/>
	/// instance on load, registers it in the game's interface layer list just above the
	/// built-in map/minimap layer (below inventory, chat, and the cursor, so those
	/// always draw over this screen), and updates it each frame while it is open.
	///
	/// The screen is shown/hidden by setting or clearing the state on the owned
	/// <see cref="UserInterface"/>; <see cref="MapPresenter"/> is the only caller.
	///
	/// Also owns the Phase 2 <see cref="WorldMapCache"/>: it renders/preloads chunk
	/// images under a small per-update budget (nearby chunks first when the map is
	/// open, slower background catch-up when closed), and every chunk texture is
	/// disposed when its world ends or the mod unloads.
	/// </summary>
	public class MapUISystem : ModSystem
	{
		private UserInterface _userInterface;
		private FullWorldMapUIState _mapState;
		private GameInterfaceLayer _hotbarLayer;

		internal WorldMapCache Cache { get; private set; }

		public override void Load()
		{
			_userInterface = new UserInterface();
			_mapState = new FullWorldMapUIState();
			Cache = new WorldMapCache(Mod.Logger);
		}

		public override void Unload()
		{
			MapPresenter.CloseFromAutoCondition();
			Cache?.InvalidateWorld();
			Cache = null;
			_userInterface?.SetState(null);
			_userInterface = null;
			_mapState = null;
			_hotbarLayer = null;
		}

		// Deliberately no PostWorldLoad override: world-load hooks can run on a
		// background loading thread where graphics calls are illegal ("most FNA3D
		// audio/graphics functions must be called on the main thread"). The cache
		// detects the new world's identity on the next main-thread UpdateWork call
		// instead, and any lifecycle request that does arrive off-thread is deferred
		// inside WorldMapCache.

		public override void OnWorldUnload()
		{
			// The world this screen was showing no longer exists (leaving a world,
			// or travelling into a subworld which replaces the current one).
			MapPresenter.CloseFromAutoCondition();
			Cache?.InvalidateWorld();
		}

		public override void UpdateUI(GameTime gameTime)
		{
			// Heal any open-state desync immediately: if the presenter thinks the map
			// is open but no screen is active (or vice versa), close cleanly. Without
			// this, a stuck IsOpen=true would keep the hotbar layer (and the screen's
			// inventory lock) suppressed indefinitely, looking like a broken UI.
			if (MapPresenter.IsOpen && _userInterface.CurrentState == null)
			{
				MapPresenter.CloseFromAutoCondition();
			}
			else if (!MapPresenter.IsOpen && _userInterface.CurrentState != null)
			{
				MapPresenter.CloseFromAutoCondition();
			}

			Cache?.UpdateWork(MapPresenter.IsOpen);

			if (MapPresenter.IsOpen)
			{
				_userInterface.Update(gameTime);
			}
		}

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
			// Remember the built-in hotbar layer so it can be hidden while the custom
			// map is open (see DrawMap). Refreshed every time the layer list is rebuilt.
			_hotbarLayer = layers.FirstOrDefault(layer => layer.Name == "Vanilla: Hotbar");

			int insertAfterIndex = layers.FindIndex(layer => layer.Name == "Vanilla: Map / Minimap");
			var mapLayer = new LegacyGameInterfaceLayer(
				"CalamityFullMap: Full World Map",
				DrawMap,
				InterfaceScaleType.UI);

			if (insertAfterIndex >= 0)
			{
				layers.Insert(insertAfterIndex + 1, mapLayer);
			}
			else
			{
				layers.Add(mapLayer);
			}
		}

		private bool DrawMap()
		{
			// This layer draws before the hotbar layer, so toggling its Active flag here
			// takes effect on this very frame: hotbar hidden while the map is open,
			// restored the frame after it closes.
			if (_hotbarLayer != null)
			{
				_hotbarLayer.Active = !MapPresenter.IsOpen;
			}

			if (!MapPresenter.IsOpen)
			{
				return true;
			}

			_userInterface.Draw(Main.spriteBatch, new GameTime());
			return true;
		}

		internal void Show()
		{
			_userInterface.SetState(_mapState);
			_userInterface.Recalculate();
			_mapState.ResetViewToFitPlayer();
			Cache?.NotifyMapOpened();
			Cache?.RequestServerReveal();
		}

		internal void Hide()
		{
			_userInterface.SetState(null);
			Cache?.NotifyMapClosed();
		}
	}
}
