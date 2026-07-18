using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using ArchiSteamFarm.Steam;
using ArchiSteamFarm.Steam.Data;
using AutoSeller.Localization;

namespace AutoSeller;

/// <summary>Per-run orchestration: fetches a bot's community inventory, matches each asset against the bot's rules, resolves a price, applies safety gates, and either logs (DryRun) or creates a listing.</summary>
internal sealed class SellEngine {
	private readonly Bot Bot;
	private readonly IReadOnlyList<SellRule> Rules;
	private readonly GlobalConfig Config;
	private readonly SellerCache Cache;
	private readonly PricingService Pricing;

	internal SellEngine(Bot bot, IReadOnlyList<SellRule> rules, GlobalConfig config, SellerCache cache, PricingService pricing) {
		ArgumentNullException.ThrowIfNull(bot);
		ArgumentNullException.ThrowIfNull(rules);
		ArgumentNullException.ThrowIfNull(config);
		ArgumentNullException.ThrowIfNull(cache);
		ArgumentNullException.ThrowIfNull(pricing);

		Bot = bot;
		Rules = rules;
		Config = config;
		Cache = cache;
		Pricing = pricing;
	}

	/// <summary>Runs a single sell pass for <see cref="Bot"/> and returns a human-readable summary.</summary>
	/// <param name="dryRun">When <see langword="true"/>, no <c>sellitem</c> POST is sent.</param>
	internal async Task<string> Run(bool dryRun) {
		uint runListed = 0;
		uint runSkipped = 0;
		uint runCapped = 0;

		// Set when the loop exits early due to a cap, so the "no matching items" line is not emitted for a capped run.
		bool stoppedByCap = false;

		// Per-rule listing counts, keyed by the rule's Name (or a synthetic key when unnamed).
		Dictionary<string, uint> ruleCounts = new(Rules.Count, StringComparer.Ordinal);

		(HashSet<Asset>? inventory, string inventoryMessage) = await Bot.Actions.GetInventory(753, 6).ConfigureAwait(false);

		if (inventory == null) {
			Bot.ArchiLogger.LogGenericWarning(string.Format(CultureInfo.InvariantCulture, Formats.InventoryFailed, Bot.BotName, inventoryMessage));

			return string.Format(CultureInfo.InvariantCulture, Formats.InventoryFailed, Bot.BotName, inventoryMessage);
		}

		// Prune the persisted listed-asset set against the live inventory: an asset ID no longer in the
		// inventory (item sold, traded away, or listing cancelled and item returned on a different ID) must
		// not block re-listing forever. The in-process race guard for the current run is preserved.
		HashSet<ulong> currentAssetIDs = new(inventory.Count);
		foreach (Asset invAsset in inventory) {
			currentAssetIDs.Add(invAsset.AssetID);
		}

		Cache.PruneListedAssetIDs(currentAssetIDs);

		ulong interRequestDelayMs = Config.InterRequestDelaySeconds * 1000UL;

		foreach (Asset asset in inventory) {
			// The run cap bounds total listings across all rules; once reached, stop the run (matching the daily-cap path) so the per-run counter is a 0/1 "cap hit" flag, not a per-item tally.
			if (runListed >= Config.MaxListingsPerRun) {
				runCapped++;
				stoppedByCap = true;
				Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.RunCapReached, Config.MaxListingsPerRun, Bot.BotName));

				break;
			}

			if (Cache.WouldExceedDailyCap(Config.MaxListingsPerDay)) {
				stoppedByCap = true;
				Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.DailyCapReached, Cache.DailyCount, Config.MaxListingsPerDay, Bot.BotName));

				break;
			}

			// Skip items already listed in this process to avoid duplicate-listing races.
			if (Cache.ListedAssetIDs.Contains(asset.AssetID)) {
				Bot.ArchiLogger.LogGenericDebug(string.Format(CultureInfo.InvariantCulture, Formats.SkippedAlreadyListed, asset.Description?.MarketHashName ?? asset.AssetID.ToString(CultureInfo.InvariantCulture)));

				continue;
			}

			if (!asset.Marketable) {
				runSkipped++;
				Bot.ArchiLogger.LogGenericDebug(string.Format(CultureInfo.InvariantCulture, Formats.SkippedNotMarketable, asset.Description?.MarketHashName ?? asset.AssetID.ToString(CultureInfo.InvariantCulture)));

				continue;
			}

			string marketHashName = asset.Description?.MarketHashName ?? "";

			if (IsBlacklisted(marketHashName)) {
				runSkipped++;
				Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.SkippedBlacklist, marketHashName));

				continue;
			}

			int ruleIndex = FindRuleIndex(asset, marketHashName);

			if (ruleIndex < 0) {
				continue;
			}

			SellRule rule = Rules[ruleIndex];
			string ruleKey = rule.Name ?? $"rule_{ruleIndex}";

			if (rule.MaxListings.HasValue && ruleCounts.GetValueOrDefault(ruleKey) >= rule.MaxListings.Value) {
				runCapped++;

				continue;
			}

			(PricingStrategy strategy, ulong undercutCents, ulong fixedCents) = ResolveStrategyParams(rule);

			ulong? price = await Pricing.ResolvePrice(asset.AppID, marketHashName, strategy, undercutCents, fixedCents).ConfigureAwait(false);

			if (price == null) {
				Bot.ArchiLogger.LogGenericWarning(string.Format(CultureInfo.InvariantCulture, Formats.PriceUnresolved, marketHashName, strategy));
				runSkipped++;

				continue;
			}

			// Absolute hard minimum, independent of any configured floor: Steam never accepts a 0-cent listing,
			// so a resolved net price of 0 (e.g. Fixed with no priceCents, or a sub-cent buy order rounded down) is never POSTed.
			if (price.Value < 1) {
				runSkipped++;
				Bot.ArchiLogger.LogGenericWarning(string.Format(CultureInfo.InvariantCulture, Formats.SkippedBelowMinimum, marketHashName));

				continue;
			}

			// The matcher's MaxPriceCents/MinPriceCents cannot be evaluated in Matches (no price exists there); enforce them here.
			uint? matchMin = rule.Match.MinPriceCents;
			uint? matchMax = rule.Match.MaxPriceCents;

			if ((matchMin.HasValue && price.Value < matchMin.Value) || (matchMax.HasValue && price.Value > matchMax.Value)) {
				runSkipped++;
				Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.SkippedMatchRange, marketHashName, price.Value, matchMin.HasValue ? matchMin.Value.ToString(CultureInfo.InvariantCulture) : "none", matchMax.HasValue ? matchMax.Value.ToString(CultureInfo.InvariantCulture) : "none"));

				continue;
			}

			uint effectiveFloor = Math.Max(Config.GlobalMinPriceCents, rule.MinPriceCents ?? 0);

			if (price < effectiveFloor && rule.OnUnsellable != UnsellableAction.SellAnyway) {
				runSkipped++;
				LogBelowFloor(rule, marketHashName, price.Value, effectiveFloor);

				continue;
			}

			uint amount = asset.Amount > 0 ? asset.Amount : 1;

			// Expensive items are never auto-sold; the user must review and list them manually. The check uses the
			// per-listing total value (unit price x amount) so a large stack of a cheap item (e.g. gems) cannot slip past on a low per-unit price.
			decimal totalValue = (decimal) price.Value * amount;

			if (totalValue > Config.ExpensiveConfirmCents) {
				runSkipped++;
				Bot.ArchiLogger.LogGenericWarning(string.Format(CultureInfo.InvariantCulture, Formats.SkippedExpensive, marketHashName, totalValue, Config.ExpensiveConfirmCents));

				continue;
			}

			if (dryRun) {
				Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.DryRunWouldSell, marketHashName, amount, price, strategy, Bot.BotName));
				runListed++;
				ruleCounts[ruleKey] = ruleCounts.GetValueOrDefault(ruleKey) + 1;

				continue;
			}

			SellItemResponse? response = await MarketRequest.SellItem(Bot, asset, amount, price.Value).ConfigureAwait(false);

			if (response?.Success != true) {
				Bot.ArchiLogger.LogGenericWarning(string.Format(CultureInfo.InvariantCulture, Formats.SellFailed, marketHashName, response?.Message ?? "unknown"));
				runSkipped++;

				continue;
			}

			Cache.RecordListing(asset.AssetID);
			runListed++;
			ruleCounts[ruleKey] = ruleCounts.GetValueOrDefault(ruleKey) + 1;
			Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.SoldItem, marketHashName, amount, price, Bot.BotName));

			if (interRequestDelayMs > 0) {
				await Task.Delay(TimeSpan.FromMilliseconds(interRequestDelayMs)).ConfigureAwait(false);
			}
		}

		// Nothing matched at all — emit an explicit line so an empty summary is not ambiguous. A capped run is not "no matches", so skip it.
		if (!stoppedByCap && runListed == 0 && runSkipped == 0 && runCapped == 0) {
			Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.NoMatchingItems, Bot.BotName));
		}

		// Confirm all Market-listing confirmations created this run in a single batch.
		if (!dryRun && runListed > 0) {
			(bool success, string message) = await ConfirmationService.ConfirmMarketListings(Bot).ConfigureAwait(false);
			Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.ConfirmResult, Bot.BotName, success ? "true" : "false", message));
		}

		await Cache.SaveNow().ConfigureAwait(false);

		return string.Format(CultureInfo.InvariantCulture, Formats.RunSummary, Bot.BotName, runListed, runSkipped, runCapped);
	}

	/// <summary>Returns the index of the first rule whose matcher accepts <paramref name="asset"/>, or <c>-1</c> when none match.</summary>
	private int FindRuleIndex(Asset asset, string marketHashName) {
		for (int i = 0; i < Rules.Count; i++) {
			if (Matches(Rules[i].Match, asset, marketHashName)) {
				return i;
			}
		}

		return -1;
	}

	private static bool Matches(ItemMatcher matcher, Asset asset, string marketHashName) {
		// Non-marketable items are pre-filtered before matching (they can never be listed), so no Marketable branch here.
		if (matcher.Types.Count > 0 && !matcher.Types.Contains(asset.Type)) {
			return false;
		}

		if (matcher.AppIDs != null && matcher.AppIDs.Count > 0 && !matcher.AppIDs.Contains(asset.RealAppID)) {
			return false;
		}

		if (matcher.AppIDBlacklist != null && matcher.AppIDBlacklist.Count > 0 && matcher.AppIDBlacklist.Contains(asset.RealAppID)) {
			return false;
		}

		if (matcher.MarketHashNames.Count > 0 && !matcher.MarketHashNames.Any(pattern => MatchesGlob(pattern, marketHashName))) {
			return false;
		}

		return true;
	}

	/// <summary>Glob match supporting a leading and/or trailing <c>*</c> wildcard. An empty pattern matches nothing (a degenerate config entry must not abort the whole run).</summary>
	private static bool MatchesGlob(string pattern, string value) {
		if (string.IsNullOrEmpty(pattern)) {
			return false;
		}

		bool prefix = pattern[0] == '*';
		bool suffix = pattern[^1] == '*';

		string core = pattern.Trim('*');

		if (core.Length == 0) {
			return true;
		}

		if (prefix && suffix) {
			return value.Contains(core, StringComparison.OrdinalIgnoreCase);
		}

		if (prefix) {
			return value.EndsWith(core, StringComparison.OrdinalIgnoreCase);
		}

		if (suffix) {
			return value.StartsWith(core, StringComparison.OrdinalIgnoreCase);
		}

		return value.Equals(core, StringComparison.OrdinalIgnoreCase);
	}

	private bool IsBlacklisted(string marketHashName) {
		if (string.IsNullOrEmpty(marketHashName) || Config.Blacklist.Count == 0) {
			return false;
		}

		return Config.Blacklist.Any(pattern => MatchesGlob(pattern, marketHashName));
	}

	/// <summary>Resolves the effective strategy and its cents parameters for a rule, falling back to the global defaults.</summary>
	private (PricingStrategy Strategy, ulong UndercutCents, ulong FixedCents) ResolveStrategyParams(SellRule rule) {
		PricingStrategy strategy = rule.Strategy ?? Config.DefaultStrategy;

		Dictionary<string, JsonElement> parameters = rule.Params.Count > 0 ? rule.Params : Config.DefaultStrategyParams;

		ulong undercutCents = parameters.TryGetValue("undercutCents", out JsonElement uc) && uc.TryGetUInt64(out ulong ucValue) ? ucValue : 1;
		ulong fixedCents = parameters.TryGetValue("priceCents", out JsonElement fc) && fc.TryGetUInt64(out ulong fcValue) ? fcValue : 0;

		return (strategy, undercutCents, fixedCents);
	}

	/// <summary>Logs a below-floor item at the verbosity implied by the rule's <see cref="UnsellableAction"/>.</summary>
	private void LogBelowFloor(SellRule rule, string marketHashName, ulong price, uint effectiveFloor) {
		if (rule.OnUnsellable == UnsellableAction.LogOnly) {
			Bot.ArchiLogger.LogGenericInfo(string.Format(CultureInfo.InvariantCulture, Formats.SkippedBelowFloor, marketHashName, price, effectiveFloor));
		} else {
			Bot.ArchiLogger.LogGenericDebug(string.Format(CultureInfo.InvariantCulture, Formats.SkippedBelowFloor, marketHashName, price, effectiveFloor));
		}
	}
}