using System;

namespace CalamityFullMap.Map
{
	/// <summary>
	/// Partial of <see cref="WorldMapCache"/>: main-thread capture and deferred
	/// lifecycle requests. This is functional state, not logging state (hence its
	/// own file rather than Cache/Logging/): texture creation/disposal are graphics
	/// operations that may only run on the game's main thread, while world
	/// load/unload hooks can run on a background loading thread. Requests arriving
	/// there set <c>_pendingInvalidate</c> and are applied by `UpdateWork` on the
	/// main thread instead.
	///
	/// The main thread id is captured lazily on the first `UpdateWork` /
	/// `DrawVisibleChunks` call — those run on the main thread by definition (game
	/// update and draw). It is deliberately not captured in the constructor:
	/// whichever thread happens to construct the cache during mod load is not
	/// guaranteed to be the game's main thread (capturing it there caused a
	/// “nothing ever renders” regression). Until captured, <c>IsMainThread</c> is
	/// false and lifecycle requests are deferred, which is the safe direction.
	/// </summary>
	public partial class WorldMapCache
	{
		private int _mainThreadId; // 0 until captured on the first main-thread call
		private bool _pendingInvalidate;

		private bool IsMainThread => _mainThreadId != 0 && Environment.CurrentManagedThreadId == _mainThreadId;

		private void CaptureMainThreadIfNeeded()
		{
			if (_mainThreadId == 0)
			{
				_mainThreadId = Environment.CurrentManagedThreadId;
			}
		}
	}
}
