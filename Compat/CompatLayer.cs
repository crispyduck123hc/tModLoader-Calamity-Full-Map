using Microsoft.Xna.Framework;
using Terraria.ModLoader;

namespace CalamityFullMap.Compat
{
	/// <summary>
	/// The only place allowed to know about other mods (Calamity, Infernum, …).
	///
	/// Phase 2 status: detection only. Most modded tiles need no special handling at
	/// all, because <c>Map.TileColorResolver</c> asks the game's own map-colour system,
	/// which already includes colours registered by the tile's own mod. This layer is
	/// the hook for the exceptions Phase 3 finds, where a specific tile still gets the
	/// wrong colour.
	///
	/// Rules for anything added here (from `plan.md` §4.4):
	/// - Soft dependencies only: never reference another mod's types at compile time.
	///   Detect it with <see cref="ModLoader.GetMod(string)"/>, call it through
	///   <c>Mod.Call</c> or public reflection, and wrap every call so a missing or
	///   changed API degrades to “no override”, never a crash.
	/// - This mod must load and work whether the other mod is absent, and regardless
	///   of load order.
	/// </summary>
	public class CompatLayer
	{
		private bool? _hasCalamity;
		private bool? _hasInfernum;

		/// <summary>Whether Calamity (`CalamityMod`) is currently loaded. Detected once, then cached.</summary>
		public bool HasCalamity
		{
			get
			{
				_hasCalamity ??= ModLoader.GetMod("CalamityMod") != null;
				return _hasCalamity.Value;
			}
		}

		/// <summary>Whether Infernum (`InfernumMode`) is currently loaded. Detected once, then cached.</summary>
		public bool HasInfernum
		{
			get
			{
				_hasInfernum ??= ModLoader.GetMod("InfernumMode") != null;
				return _hasInfernum.Value;
			}
		}

		/// <summary>
		/// Ask other mods for a colour override for one tile. Called by
		/// <c>TileColorResolver</c> after the game's own colour has been computed, so an
		/// override only ever needs to fix cases the engine gets wrong.
		/// Returns false (Phase 2 behaviour) when no override applies.
		/// </summary>
		public bool TryOverrideColor(int tileX, int tileY, out Color color)
		{
			color = default;

			// Touching the cached detection here keeps the “which mods are present”
			// question answered exactly once per mod load, not once per tile.
			_ = HasCalamity;
			_ = HasInfernum;

			// Phase 3: Calamity/Infernum-specific corrections go here.
			return false;
		}
	}
}
