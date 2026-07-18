using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using ArchiSteamFarm.Helpers.Json;

namespace AutoSeller;

/// <summary>Global AutoSeller settings, loaded once from the ASF-level <c>AutoSeller.json</c> additional properties.</summary>
internal sealed class GlobalConfig {
	/// <summary>Master switch; per-bot <c>EnableAutoSeller</c> is still required for a bot to be active.</summary>
	[JsonInclude]
	public bool EnableAutoSeller { get; private set; }

	/// <summary>When <see langword="true"/>, no <c>sellitem</c> POST is sent — only "would sell" log lines. Default <see langword="true"/> for a safe first run.</summary>
	[JsonInclude]
	public bool DryRun { get; private set; } = true;

	/// <summary>Hard cap on listings created in a single sell run across all rules for one bot.</summary>
	[JsonInclude]
	public uint MaxListingsPerRun { get; private set; } = 50;

	/// <summary>Hard cap on listings created per UTC day per bot, persisted in <c>SellerCache</c>. <c>0</c> means "block all listings today" (fail-safe), not "no cap".</summary>
	[JsonInclude]
	public uint MaxListingsPerDay { get; private set; } = 200;

	/// <summary>Time-to-live of cached <c>priceoverview</c> responses (the endpoint is limited to 20/min, 1000/day). <c>0</c> disables caching (every Median call refetches).</summary>
	[JsonInclude]
	public ushort PriceCacheTtlMinutes { get; private set; } = 60;

	/// <summary>Extra delay between <c>sellitem</c> POSTs, on top of ASF's own <c>WebLimiterDelay</c>.</summary>
	[JsonInclude]
	public ushort InterRequestDelaySeconds { get; private set; } = 3;

	/// <summary>Global minimum net price (cents). Items resolving below this fall back to the rule's <see cref="SellRule.OnUnsellable"/> action. An absolute 1-cent hard minimum is enforced regardless of this value.</summary>
	[JsonInclude]
	public uint GlobalMinPriceCents { get; private set; } = 3;

	/// <summary>Items whose per-listing total value (unit price x amount, in cents) exceeds this are never auto-sold; they are logged for manual confirmation. Using the total (not the per-unit price) prevents a large stack of a cheap item (e.g. gems) from bypassing the gate.</summary>
	[JsonInclude]
	public uint ExpensiveConfirmCents { get; private set; } = 100;

	/// <summary>Backstop interval between auto-runs (minutes). <c>0</c> disables the backstop timer (only <c>OnBotFarmingFinished</c> and <c>sellnow</c> trigger runs).</summary>
	[JsonInclude]
	public ushort RunIntervalMinutes { get; private set; } = 60;

	/// <summary>Default pricing strategy used when a rule does not specify one.</summary>
	[JsonInclude]
	public PricingStrategy DefaultStrategy { get; private set; } = PricingStrategy.UndercutLowest;

	/// <summary>Parameters for <see cref="DefaultStrategy"/>, keyed by parameter name.</summary>
	[JsonInclude]
	public Dictionary<string, JsonElement> DefaultStrategyParams { get; private set; } = new();

	/// <summary>Global market-hash-name blacklist (glob patterns); matched items are never listed.</summary>
	[JsonInclude]
	public HashSet<string> Blacklist { get; private set; } = new();

	/// <summary>Returns a safe default configuration used when <c>AutoSeller.json</c> is absent or unreadable.</summary>
	internal static GlobalConfig Default() => new();

	/// <summary>Reads the global config from ASF-level additional properties, returning <see langword="null"/> when absent.</summary>
	internal static GlobalConfig? Load(IReadOnlyDictionary<string, JsonElement>? additionalConfigProperties) {
		if (additionalConfigProperties == null) {
			return null;
		}

		foreach (KeyValuePair<string, JsonElement> property in additionalConfigProperties) {
			if (property.Key == "AutoSellerConfig" && property.Value.ValueKind == JsonValueKind.Object) {
				GlobalConfig? config = property.Value.ToJsonObject<GlobalConfig>();

				return config;
			}
		}

		return null;
	}
}

/// <summary>Pricing strategy for a sell rule.</summary>
internal enum PricingStrategy {
	/// <summary>Match the cheapest active listing's net price minus <paramref name="undercutCents"/> cents.</summary>
	UndercutLowest,

	/// <summary>Match the cheapest active listing's net price exactly.</summary>
	LowestListing,

	/// <summary>Fixed net price (<paramref name="priceCents"/> cents).</summary>
	Fixed,

	/// <summary>Match the highest active buy order for an instant sale.</summary>
	HighestBuyOrder,

	/// <summary>The 24h median price from <c>priceoverview</c>.</summary>
	Median
}

/// <summary>Action to take when an item resolves below the price floor and cannot be sold.</summary>
internal enum UnsellableAction {
	/// <summary>List it anyway at the resolved price, ignoring the floor. Use only with care.</summary>
	SellAnyway,

	/// <summary>Do not list the item.</summary>
	Skip,

	/// <summary>Do not list, and emit an explicit log line.</summary>
	LogOnly
}