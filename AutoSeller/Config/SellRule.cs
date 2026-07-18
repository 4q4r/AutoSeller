using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using ArchiSteamFarm.Steam.Data;

namespace AutoSeller;

/// <summary>A single per-bot sell rule: which items to sell, at what price, and how to handle items below the floor.</summary>
[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by System.Text.Json deserialization (ToJsonObject<List<SellRule>>) via reflection, not by a constructor the analyzer can see.")]
internal sealed class SellRule {
	/// <summary>Human-readable label used in logs.</summary>
	[JsonInclude]
	public string? Name { get; private set; }

	/// <summary>Matcher that decides which inventory items this rule applies to.</summary>
	[JsonInclude]
	public ItemMatcher Match { get; private set; } = new();

	/// <summary>Pricing strategy for matched items. When unset, the global <see cref="GlobalConfig.DefaultStrategy"/> is used.</summary>
	[JsonInclude]
	public PricingStrategy? Strategy { get; private set; }

	/// <summary>Strategy parameters (e.g. <c>undercutCents</c>, <c>priceCents</c>), overriding the global defaults.</summary>
	[JsonInclude]
	public Dictionary<string, JsonElement> Params { get; private set; } = new();

	/// <summary>Per-rule minimum net price (cents). Overrides the global floor when higher.</summary>
	[JsonInclude]
	public uint? MinPriceCents { get; private set; }

	/// <summary>Per-rule per-run cap on listings created by this rule.</summary>
	[JsonInclude]
	public uint? MaxListings { get; private set; }

	/// <summary>Action when the resolved price falls below the effective floor.</summary>
	[JsonInclude]
	public UnsellableAction OnUnsellable { get; private set; } = UnsellableAction.Skip;
}

/// <summary>Filter that selects which inventory items a <see cref="SellRule"/> applies to.</summary>
internal sealed class ItemMatcher {
	/// <summary>Asset types to match (e.g. <c>TradingCard</c>, <c>FoilTradingCard</c>, <c>BoosterPack</c>). Empty means any type.</summary>
	[JsonInclude]
	public HashSet<EAssetType> Types { get; private set; } = new();

	/// <summary><c>"all"</c> (default), or a whitelist of real app IDs, or a blacklist when prefixed items are listed.</summary>
	/// <remarks>Use <see cref="AppIDBlacklist"/> for exclusion; an empty whitelist matches every app ID.</remarks>
	[JsonInclude]
	public HashSet<uint>? AppIDs { get; private set; }

	/// <summary>When set, matched items whose real app ID is in this set are excluded.</summary>
	[JsonInclude]
	public HashSet<uint>? AppIDBlacklist { get; private set; }

	/// <summary>Glob patterns for <c>market_hash_name</c> (e.g. <c>Genuine*</c>). Empty means any name.</summary>
	[JsonInclude]
	public HashSet<string> MarketHashNames { get; private set; } = new();

	/// <summary>Only match items whose current cheapest-listing net price is at or below this (cents).</summary>
	[JsonInclude]
	public uint? MaxPriceCents { get; private set; }

	/// <summary>Only match items whose current cheapest-listing net price is at or above this (cents).</summary>
	[JsonInclude]
	public uint? MinPriceCents { get; private set; }
}