using AutoSeller.Localization;

namespace AutoSeller;

/// <summary>
/// Cached localized format strings passed to <see cref="string.Format(string, object[])"/>. Caching the
/// resource lookup avoids re-resolving it on every call; formatting under
/// <see cref="System.Globalization.CultureInfo.InvariantCulture"/> keeps the output locale-independent (CA1305).
/// </summary>
/// <remarks>
/// These fields are plain <see cref="string"/> (not <see cref="System.Text.CompositeFormat"/>) deliberately: ASF's
/// OS-specific (trimmed) runtime build removes <c>CompositeFormat</c> from the trimmed runtime because the host
/// itself never references it, so any <c>static readonly CompositeFormat</c> field trips a
/// <c>TypeLoadException</c> on plugin init. Plain cached strings format identically via the
/// <c>string.Format(IFormatProvider, string, object[])</c> overload that all call sites already use.
/// </remarks>
internal static class Formats {
	/// <summary>AutoSeller disabled for a bot because its per-bot <c>EnableAutoSeller</c> flag is false.</summary>
	internal static readonly string DisabledByConfig = Strings.DisabledByConfig;

	/// <summary>AutoSeller enabled for a bot with N rule(s).</summary>
	internal static readonly string EnabledForBot = Strings.EnabledForBot;

	/// <summary>Global DryRun flag value reported once at ASF init.</summary>
	internal static readonly string GlobalDryRun = Strings.GlobalDryRun;

	/// <summary>DryRun "would sell" line.</summary>
	internal static readonly string DryRunWouldSell = Strings.DryRunWouldSell;

	/// <summary>Successful sell, listing pending confirmation.</summary>
	internal static readonly string SoldItem = Strings.SoldItem;

	/// <summary>Failed sell with the Steam error message.</summary>
	internal static readonly string SellFailed = Strings.SellFailed;

	/// <summary>Skipped because the resolved price is below the floor.</summary>
	internal static readonly string SkippedBelowFloor = Strings.SkippedBelowFloor;

	/// <summary>Skipped because the resolved net price is 0, below the absolute 1-cent hard minimum.</summary>
	internal static readonly string SkippedBelowMinimum = Strings.SkippedBelowMinimum;

	/// <summary>Skipped because the resolved price is outside the rule's match price range.</summary>
	internal static readonly string SkippedMatchRange = Strings.SkippedMatchRange;

	/// <summary>Skipped because the price exceeds the expensive-confirmation cap.</summary>
	internal static readonly string SkippedExpensive = Strings.SkippedExpensive;

	/// <summary>Skipped because the item matches the blacklist.</summary>
	internal static readonly string SkippedBlacklist = Strings.SkippedBlacklist;

	/// <summary>Skipped because the asset is not marketable.</summary>
	internal static readonly string SkippedNotMarketable = Strings.SkippedNotMarketable;

	/// <summary>Skipped because the asset was already listed earlier in this process.</summary>
	internal static readonly string SkippedAlreadyListed = Strings.SkippedAlreadyListed;

	/// <summary>Daily cap reached, run stops.</summary>
	internal static readonly string DailyCapReached = Strings.DailyCapReached;

	/// <summary>Per-run cap reached, run stops.</summary>
	internal static readonly string RunCapReached = Strings.RunCapReached;

	/// <summary>Run summary reported at the end of a pass.</summary>
	internal static readonly string RunSummary = Strings.RunSummary;

	/// <summary>Market-listing confirmation batch result.</summary>
	internal static readonly string ConfirmResult = Strings.ConfirmResult;

	/// <summary>Price could not be resolved for an item.</summary>
	internal static readonly string PriceUnresolved = Strings.PriceUnresolved;

	/// <summary>Status header returned by <c>sellerstatus</c>.</summary>
	internal static readonly string StatusHeader = Strings.StatusHeader;

	/// <summary>DryRun override toggled by the <c>sellerdryrun</c> command.</summary>
	internal static readonly string DryRunToggled = Strings.DryRunToggled;

	/// <summary>Sell-now triggered for a bot.</summary>
	internal static readonly string SellNowStarted = Strings.SellNowStarted;

	/// <summary>No inventory items matched any rule for a bot.</summary>
	internal static readonly string NoMatchingItems = Strings.NoMatchingItems;

	/// <summary>Inventory fetch failed for a bot.</summary>
	internal static readonly string InventoryFailed = Strings.InventoryFailed;

	/// <summary>ASF's own localized "bot not found" message, cached because it is formatted from two command call sites.</summary>
	internal static readonly string BotNotFound = ArchiSteamFarm.Localization.Strings.BotNotFound;
}