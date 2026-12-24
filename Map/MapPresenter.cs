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
	/// Phase 0 showed the game's built-in fullscreen map. Phase 1 shows this mod's own
	/// <c>UI.FullWorldMapUIState</c> screen instead (placeholder world area for now;
	/// Phase 2 draws the real rendered tiles through the same screen).
	/// <c>Systems.MapToggleSystem</c> only calls <see cref="Toggle"/>, so it did not
	/// need to change for this swap, and will not need to change in Phase 2 either.
	///
	/// Unlike Phase 0, the custom screen renders independently of the player's
	/// built-in “Map Enabled” setting (<c>Main.mapEnabled</c>), and opening it does not
	/// close the player's inventory — the input guards in
	/// <c>Systems.MapToggleSystem</c> remain responsible for when toggling is allowed.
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

			// Replace the built-in fullscreen map if it happens to be open, rather
			// than leaving both maps up at once.
			Main.mapFullscreen = false;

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
