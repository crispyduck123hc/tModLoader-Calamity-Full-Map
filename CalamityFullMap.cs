using Microsoft.Xna.Framework.Input;
using Terraria.ModLoader;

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
		/// <summary>
		/// The user-rebindable key that toggles the map. Registered once in <see cref="Load"/>
		/// and checked every update by <c>Systems.MapToggleSystem</c>. Later phases reuse
		/// this same bind, so the key assignment users choose now carries over unchanged.
		/// </summary>
		public static ModKeybind ToggleMapKey { get; private set; }

		public override void Load()
		{
			// Default is the `~ key (top-left of most keyboards), deliberately NOT M:
			// M is the built-in fullscreen-map key, and binding both to M would make the
			// game and this mod toggle the map twice in the same update, cancelling out.
			// Users can change this at any time in Settings > Keybinds; the new choice is
			// remembered by tModLoader. Avoid reassigning it to the same key as the
			// built-in fullscreen map for the reason above.
			ToggleMapKey = KeybindLoader.RegisterKeybind(this, "ShowFullWorldMap", Keys.OemTilde);
		}

		public override void Unload()
		{
			// Static references must be released on unload, or they leak across
			// "Build + Reload" cycles and refer to the previous load of the mod.
			ToggleMapKey = null;
		}
	}
}
