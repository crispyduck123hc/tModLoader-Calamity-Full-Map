using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using CalamityFullMap.Map;

namespace CalamityFullMap.Systems
{
	/// <summary>
	/// Phase 0 input handling: watches the toggle key once per game update and asks
	/// <see cref="MapPresenter"/> to open or close the map.
	///
	/// This class only decides <em>when</em> to toggle and whether toggling is allowed
	/// right now. It does not know <em>how</em> the map is shown, so later phases can
	/// swap the display (built-in map now, custom screen in Phase 1) without touching
	/// this file.
	/// </summary>
	public class MapToggleSystem : ModSystem
	{
		public override void PostUpdateInput()
		{
			// JustPressed is true for exactly one update per key press, so polling it
			// here toggles exactly once per press. Never poll the raw keyboard instead:
			// a ModKeybind is what lets users rebind the action in Settings > Keybinds.
			if (CalamityFullMap.ToggleMapKey?.JustPressed != true)
			{
				return;
			}

			if (!CanToggleMapNow())
			{
				return;
			}

			MapPresenter.Toggle();
		}

		/// <summary>
		/// Toggling is only allowed in a live world, with a living player, and while
		/// the player is not typing into a text field. The typing checks mirror what
		/// tModLoader itself uses to suppress keybinds while chatting
		/// (<c>ModKeybind.RetroCurrent</c>): <see cref="Main.drawingPlayerChat"/> covers
		/// the chat box, <c>talkNPC</c>/<c>sign</c> cover NPC dialogue and sign editing,
		/// and <see cref="Main.editChest"/> covers renaming a chest.
		/// </summary>
		private static bool CanToggleMapNow()
		{
			// The dedicated server has no local player or screen; input is client-only.
			if (Main.netMode == NetmodeID.Server)
			{
				return false;
			}

			if (Main.gameMenu)
			{
				return false;
			}

			Player player = Main.LocalPlayer;
			if (player == null || !player.active || player.dead)
			{
				return false;
			}

			if (Main.drawingPlayerChat || Main.editSign || Main.editChest)
			{
				return false;
			}

			if (player.talkNPC != -1 || player.sign != -1)
			{
				return false;
			}

			return true;
		}
	}
}
