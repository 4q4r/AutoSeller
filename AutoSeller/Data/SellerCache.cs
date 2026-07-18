using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using ArchiSteamFarm.Collections;
using ArchiSteamFarm.Core;
using ArchiSteamFarm.Helpers;
using ArchiSteamFarm.Helpers.Json;

namespace AutoSeller;

/// <summary>Per-bot persisted state: asset IDs listed in this process and a UTC-daily counter for <c>MaxListingsPerDay</c>.</summary>
internal sealed class SellerCache : SerializableFile {
	private static readonly TimeSpan SaveDebounceDelay = TimeSpan.FromSeconds(5);

	private Timer? SaveTimer;

	/// <summary>Asset IDs that have already been listed in this process, to avoid double-listing races.</summary>
	[JsonInclude]
	[JsonDisallowNull]
	internal ConcurrentHashSet<ulong> ListedAssetIDs { get; private set; } = new();

	/// <summary>Number of listings created on <see cref="DailyDate"/> (UTC).</summary>
	[JsonInclude]
	internal uint DailyCount { get; private set; }

	/// <summary>The UTC date (<c>yyyy-MM-dd</c>) for which <see cref="DailyCount"/> applies.</summary>
	[JsonInclude]
	internal string DailyDate { get; private set; } = "";

	[JsonConstructor]
	private SellerCache() {
		// Debounced save: a burst of RecordListing calls collapses into a single deferred write. The timer
		// callback is fire-and-forget, so wrap Save() in try/catch to keep a transient failure from surfacing
		// as an unobserved exception and killing future ticks.
		SaveTimer = new Timer(
			async _ => {
				try {
					await Save().ConfigureAwait(false);
				} catch (Exception e) {
					ASF.ArchiLogger.LogGenericException(e);
				}
			},
			null,
			Timeout.Infinite,
			Timeout.Infinite
		);
	}

	private SellerCache(string filePath) : this() {
		ArgumentException.ThrowIfNullOrEmpty(filePath);
		FilePath = filePath;
	}

	protected override Task Save() => Save(this);

	/// <summary>Flushes the cache to disk immediately. Called once at the end of a sell run.</summary>
	internal Task SaveNow() => Save();

	protected override void Dispose(bool disposing) {
		if (disposing) {
			SaveTimer?.Dispose();
			SaveTimer = null;
		}

		base.Dispose(disposing);
	}

	/// <summary>Loads the cache from <paramref name="filePath"/>, or creates a fresh one when it does not exist.</summary>
	internal static async Task<SellerCache> CreateOrLoad(string filePath) {
		ArgumentException.ThrowIfNullOrEmpty(filePath);

		if (!File.Exists(filePath)) {
			return new SellerCache(filePath);
		}

		SellerCache? cache;
		try {
			string json = await File.ReadAllTextAsync(filePath).ConfigureAwait(false);
			cache = string.IsNullOrEmpty(json) ? null : json.ToJsonObject<SellerCache>();
		} catch (Exception e) {
			ASF.ArchiLogger.LogGenericException(e);
			cache = null;
		}

		// Fall back to a fresh cache on any read failure — a corrupt file must never block selling.
		if (cache == null) {
			return new SellerCache(filePath);
		}

		cache.FilePath = filePath;
		cache.ResetDailyCounterIfNeeded();

		return cache;
	}

	/// <summary>Records a listed asset ID and bumps the daily counter, persisting on a debounced timer.</summary>
	internal void RecordListing(ulong assetID) {
		if (!ListedAssetIDs.Add(assetID)) {
			return;
		}

		ResetDailyCounterIfNeeded();
		DailyCount++;
		ScheduleSave();
	}

	/// <summary>Returns <see langword="true"/> when one more listing would exceed the daily cap.</summary>
	/// <remarks>A <paramref name="cap"/> of <c>0</c> means "block all listings today" (<see cref="DailyCount"/> &gt;= 0 is always true), not "no cap". Fail-safe for a money feature.</remarks>
	internal bool WouldExceedDailyCap(uint cap) {
		ResetDailyCounterIfNeeded();

		return DailyCount >= cap;
	}

	/// <summary>Drops listed-asset IDs that are no longer in the live inventory, so a cancelled or sold listing (or an item that left and returned on a new ID) can be re-listed and the persisted set does not grow without bound.</summary>
	/// <remarks>Called once at the start of each run, under the per-bot run semaphore, so no concurrent writer mutates <see cref="ListedAssetIDs"/>.</remarks>
	internal void PruneListedAssetIDs(HashSet<ulong> currentAssetIDs) {
		ArgumentNullException.ThrowIfNull(currentAssetIDs);

		// Rebuild with only IDs still present in the inventory. The in-process dedup guard for the current run is unaffected.
		ListedAssetIDs = new ConcurrentHashSet<ulong>(ListedAssetIDs.Where(id => currentAssetIDs.Contains(id)));
	}

	private void ResetDailyCounterIfNeeded() {
		string today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

		if (DailyDate != today) {
			DailyDate = today;
			DailyCount = 0;
		}
	}

	private void ScheduleSave() => SaveTimer?.Change(SaveDebounceDelay, Timeout.InfiniteTimeSpan);
}