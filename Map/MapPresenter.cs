using Terraria;
using Terraria.Audio;
using Terraria.ID;
using Terraria.ModLoader;
using CalamityFullMap.Systems;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// The single place that decides how the map is shown or hidden.
	///
	/// Phase 0 showed the game's built-in fullscreen map. Phase 1 showed this mod's
	/// own <c>UI.FullWorldMapUIState</c> screen with a placeholder world area; Phase 2
	/// draws the real rendered tiles through that same screen and camera.
	/// <c>Systems.MapToggleSystem</c> only calls <see cref="Toggle"/>, so it did not
	/// need to change for either swap.
	///
	/// Unlike Phase 0, the custom screen renders independently of the player's
	/// built-in “Map Enabled” setting (<c>Main.mapEnabled</c>). The inventory is never
	/// open at the same time as this screen: opening the map closes it, the screen
	/// forces it closed every update while open, and Esc closes the map instead of
	/// opening the inventory (see <c>UI.FullWorldMapUIState.Update</c>).
	/// </summary>
	public static class MapPresenter
	{
		/// <summary>
		/// Whether the custom map screen is currently open. Tracked here rather than
		/// read from the game (the game has no state for this screen), and kept in
		/// sync by every close path: the toggle key, Esc, and the automatic closes in
		/// <c>UI.FullWorldMapUIState</c> / <c>Systems.MapUISystem</c>, which all call
		/// <see cref="Close"/> or <see cref="CloseFromAutoCondition"/>.
		/// </summary>
		public static bool IsOpen { get; private set; }

		public static void Toggle()
		{
			if (IsOpen)
			{
				Close();
			}
			else
			{
				Open();
			}
		}

		public static void Open()
		{
			MapUISystem uiSystem = ModContent.GetInstance<MapUISystem>();
			if (uiSystem == null)
			{
				return;
			}

			// Snapshot semantics: the cache refreshes in the background while this
			// screen is closed; opening presents that snapshot frozen. Tiles changed
			// while the map is open appear on the next open, never live, so the
			// displayed image cannot flicker or change under the player.

			// Replace the built-in fullscreen map if it happens to be open, rather
			// than leaving both maps up at once, and close the inventory: the two are
			// never open together with this screen.
			Main.mapFullscreen = false;
			Main.playerInventory = false;
			if (Main.LocalPlayer != null)
			{
				Main.LocalPlayer.releaseInventory = false;
			}

			uiSystem.Show();
			IsOpen = true;
			SoundEngine.PlaySound(SoundID.MenuOpen);
		}

		public static void Close()
		{
			CloseInternal(playSound: true);
		}

		/// <summary>
		/// Close because the situation ended (death, leaving the world, another menu
		/// opened) rather than because the player asked to close the map, so no close
		/// sound is played.
		/// </summary>
		internal static void CloseFromAutoCondition()
		{
			CloseInternal(playSound: false);
		}

		private static void CloseInternal(bool playSound)
		{
			bool wasOpen = IsOpen;

			ModContent.GetInstance<MapUISystem>()?.Hide();
			IsOpen = false;

			if (wasOpen && playSound)
			{
				SoundEngine.PlaySound(SoundID.MenuClose);
			}
		}
	}
}
