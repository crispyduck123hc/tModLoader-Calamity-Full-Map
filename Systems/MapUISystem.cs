using System.Collections.Generic;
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
	/// </summary>
	public class MapUISystem : ModSystem
	{
		private UserInterface _userInterface;
		private FullWorldMapUIState _mapState;

		public override void Load()
		{
			_userInterface = new UserInterface();
			_mapState = new FullWorldMapUIState();
		}

		public override void Unload()
		{
			_userInterface?.SetState(null);
			_userInterface = null;
			_mapState = null;
		}

		public override void OnWorldUnload()
		{
			// The world this screen was showing no longer exists (leaving a world,
			// or travelling into a subworld which replaces the current one).
			MapPresenter.CloseFromAutoCondition();
		}

		public override void UpdateUI(GameTime gameTime)
		{
			if (MapPresenter.IsOpen)
			{
				_userInterface.Update(gameTime);
			}
		}

		public override void ModifyInterfaceLayers(List<GameInterfaceLayer> layers)
		{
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
		}

		internal void Hide()
		{
			_userInterface.SetState(null);
		}
	}
}
