using Terraria;
using Terraria.Audio;
using Terraria.ID;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// The single place that decides how the map is shown or hidden.
	///
	/// Phase 0 implementation: open and close the game's built-in fullscreen map.
	/// Phase 1 will replace the bodies of these methods with showing/hiding this
	/// mod's own <c>FullWorldMapUIState</c> instead. <c>Systems.MapToggleSystem</c>
	/// only calls <see cref="Toggle"/>, so it will not need to change when that happens.
	///
	/// Note on the built-in map fields (checked against the installed tModLoader):
	/// <see cref="Main.mapFullscreen"/> is the open/closed state of the fullscreen map.
	/// <see cref="Main.mapEnabled"/> is <em>not</em> the open state — it is the player's
	/// "Map Enabled" setting, and the built-in map draws nothing while it is off.
	/// <see cref="Player.TryOpeningFullscreenMap"/> respects that setting and also does
	/// the rest of the vanilla open steps (closes inventory and NPC dialogue, resets the
	/// map zoom, plays the open sound), so opening reuses it instead of setting fields
	/// by hand.
	/// </summary>
	public static class MapPresenter
	{
		/// <summary>
		/// Whether the map is currently open. Derived from the game's own state rather
		/// than tracked separately, so closing the map any other way — the inventory
		/// key/Esc, the map's own close button, opening inventory, dying, leaving the
		/// world — is picked up automatically with nothing to stay in sync.
		/// </summary>
		public static bool IsOpen => Main.mapFullscreen;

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
			// No-op if the player has turned the built-in map off in their settings
			// (Main.mapEnabled == false). That matches the built-in M key's behaviour
			// for Phase 0; from Phase 1 the custom screen renders independently of
			// that setting.
			Main.LocalPlayer.TryOpeningFullscreenMap();
		}

		public static void Close()
		{
			// Same close sound the game plays when its own map key closes the map.
			SoundEngine.PlaySound(SoundID.MenuClose);
			Main.mapFullscreen = false;
		}
	}
}
