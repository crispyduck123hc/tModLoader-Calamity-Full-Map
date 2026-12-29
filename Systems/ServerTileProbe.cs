using System.Diagnostics;
using Terraria;
using Terraria.ModLoader;

namespace CalamityFullMap.Systems
{
	/// <summary>
	/// Diagnostic probes for the Host-&amp;-Play server-context problem (Phase 5).
	///
	/// ModSystem hooks (PostUpdatePlayers etc.) only ever run in client context in a
	/// listen server, so the server's tile copy is never visible from them. These
	/// hooks instead run *inside* simulation updates — tile random updates, per-player
	/// post-update (local player in client sections, remote players in server
	/// sections) — on the main thread while the frame
	/// is simulating the world. Each probe periodically samples the bottom-corner
	/// solid-tile fraction (see ServerRevealSystem.SampleBottomCornerSolidFraction):
	/// a probe that observes server tiles will report a high percentage, one that
	/// observes the client copy will report ~0% for that unsynced corner. If a probe
	/// sees server tiles, it hands off to ServerRevealSystem production.
	///
	/// Sampling is repeated every ~10 seconds (not just on the first call, which can
	/// happen during world loading before tiles exist) until the probe has seen
	/// server tiles, so a load-time false negative cannot stick. These classes must
	/// be public: tModLoader only instantiates public content classes — internal
	/// ones are silently skipped (the likely reason no probe lines appeared in the
	/// previous session). They are diagnostic scaffolding: remove all but a winning
	/// production hook once one is identified.
	/// </summary>
	public sealed class ServerTileProbe : GlobalTile
	{
		private long _nextSampleTimestamp;

		public override void RandomUpdate(int i, int j, int type)
		{
			long now = Stopwatch.GetTimestamp();
			if (now < _nextSampleTimestamp)
			{
				return;
			}

			_nextSampleTimestamp = now + Stopwatch.Frequency * 10;
			ModContent.GetInstance<ServerRevealSystem>()?.ProcessFromProbe(nameof(GlobalTile) + "." + nameof(RandomUpdate));
		}
	}

	public sealed class ServerPlayerProbe : ModPlayer
	{
		private long _nextSampleTimestamp;

		public override void PostUpdate()
		{
			long now = Stopwatch.GetTimestamp();
			if (now < _nextSampleTimestamp)
			{
				return;
			}

			_nextSampleTimestamp = now + Stopwatch.Frequency * 10;
			string probeName = Player.whoAmI == Main.myPlayer
				? "ModPlayer.PostUpdate(local)"
				: "ModPlayer.PostUpdate(remote)";
			ModContent.GetInstance<ServerRevealSystem>()?.ProcessFromProbe(probeName);
		}
	}

	// NOTE: there is deliberately no ModNPC probe here. A public ModNPC subclass
	// makes tModLoader require a sprite texture named after the class
	// (Systems/<ClassName>.png); without one the whole mod fails to load
	// (MissingResourceException at startup). The GlobalTile and ModPlayer probes
	// above have no texture requirement and cover the simulation-section moments.
}
