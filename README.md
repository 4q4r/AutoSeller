# ASF Auto Seller

An [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm) plugin that automatically sells Steam Community Market drops (trading cards, foils, booster packs, profile backgrounds, emoticons, gems) for bots whose Steam Guard Mobile Authenticator (2FA) is managed by ASF, and auto-confirms the resulting market listings.

It is **sell-only**: it lists inventory items on the Community Market and confirms the listings through ASF's 2FA. It does not craft badges, turn items into gems, or transfer inventory.

## Requirements

- **ArchiSteamFarm 6.3.7.0** or newer (built and tested against the `justarchi/archisteamfarm:latest` runtime, .NET 10).
- The target bot's 2FA must be managed by ASF (`HasMobileAuthenticator`). A bot without an ASF-managed authenticator cannot confirm market listings, so AutoSeller stays disabled for it with a warning — it is never silently active.
- Localization is **English only**.

## Install

AutoSeller registers for ASF's plugin auto-update, so once the plugin is in place ASF pulls new releases from this repository on its own.

Manual install: copy `AutoSeller.dll` into `<ASF>/plugins/AutoSeller/` and restart ASF. Build it from source with `./build.sh` (see below), or take the `AutoSeller.dll` from a [release](https://github.com/4q4r/AutoSeller/releases).

> **Note on ASF's `latest` (OS-specific) image:** that runtime is trimmed and removes `System.Text.CompositeFormat`. AutoSeller deliberately caches plain localized strings instead of `CompositeFormat` so it loads cleanly on the trimmed runtime. Do not "helpfully" switch the format cache back to `CompositeFormat` — it will throw `TypeLoadException` on plugin init.

## Configuration

### Global — ASF-level `AutoSellerConfig`

Add an `AutoSellerConfig` object to ASF's global additional properties (the same place other global plugin config goes):

```json
"AutoSellerConfig": {
  "DryRun": true,
  "MaxListingsPerRun": 50,
  "MaxListingsPerDay": 200,
  "PriceCacheTtlMinutes": 60,
  "InterRequestDelaySeconds": 3,
  "GlobalMinPriceCents": 3,
  "ExpensiveConfirmCents": 100,
  "RunIntervalMinutes": 60,
  "DefaultStrategy": "UndercutLowest",
  "DefaultStrategyParams": { "undercutCents": 1 },
  "Blacklist": []
}
```

| Field | Default | Meaning |
| --- | --- | --- |
| `DryRun` | `true` | No `sellitem` POST is sent — only "would sell" log lines. **Leave on for the first run** and review the logged prices before going live. |
| `MaxListingsPerRun` | `50` | Hard cap on listings created in a single sell run, across all rules, per bot. |
| `MaxListingsPerDay` | `200` | Hard cap per UTC day per bot, persisted in `SellerCache`. `0` means "block all listings today", not "no cap". |
| `PriceCacheTtlMinutes` | `60` | TTL of cached `priceoverview` responses (the endpoint is limited to 20/min, 1000/day). `0` disables caching. |
| `InterRequestDelaySeconds` | `3` | Extra delay between `sellitem` POSTs, on top of ASF's own `WebLimiterDelay`. |
| `GlobalMinPriceCents` | `3` | Global minimum net price. Items resolving below this fall back to the rule's `OnUnsellable`. An absolute 1-cent hard minimum is always enforced. |
| `ExpensiveConfirmCents` | `100` | Items whose listing **total** (unit price × amount) exceeds this are never auto-sold; they are logged for manual confirmation. The total is used so a large stack of a cheap item (e.g. gems) cannot bypass the gate. |
| `RunIntervalMinutes` | `60` | Backstop interval between auto-runs. `0` disables the timer — only `OnBotFarmingFinished` and `!sellnow` trigger runs. |
| `DefaultStrategy` | `UndercutLowest` | Strategy used when a rule does not specify one. |
| `DefaultStrategyParams` | `{ "undercutCents": 1 }` | Parameters for `DefaultStrategy`. |
| `Blacklist` | `[]` | Global `market_hash_name` glob blacklist (e.g. `"Genuine*"`, `"Unusual*"`). Matched items are never listed. |

### Per-bot — `EnableAutoSeller` and `AutoSellerRules`

In a bot's own additional properties (`<BotName>.json`):

```json
"EnableAutoSeller": true,
"AutoSellerRules": [
  {
    "Name": "foils",
    "Match": { "Types": ["FoilTradingCard"] },
    "Strategy": "UndercutLowest",
    "Params": { "undercutCents": 1 },
    "MinPriceCents": 10,
    "MaxListings": 20,
    "OnUnsellable": "SellAnyway"
  },
  {
    "Name": "boosters-instant",
    "Match": { "Types": ["BoosterPack"] },
    "Strategy": "HighestBuyOrder",
    "MaxListings": 10
  }
]
```

A rule's `Match` selects which inventory items it applies to:

| Field | Meaning |
| --- | --- |
| `Types` | `EAssetType` set: `TradingCard`, `FoilTradingCard`, `BoosterPack`, `ProfileBackground`, `Emoticon`, `SteamGems`, `SaleItem`, `Consumable`, `ProfileModifier`, … Empty = any type. |
| `AppIDs` | Whitelist of real app IDs. Empty/absent = any app. |
| `AppIDBlacklist` | Excluded real app IDs. |
| `MarketHashNames` | Glob patterns for `market_hash_name` (e.g. `"Genuine*"`). Empty = any name. |
| `MinPriceCents` / `MaxPriceCents` | Only match items whose current cheapest-listing net price is within this range. |

`OnUnsellable` decides what happens when the resolved price is below the effective floor (`Skip` = do not list, `SellAnyway` = list at the resolved price ignoring the floor, `LogOnly` = do not list and emit an explicit log line).

### Pricing strategies

| Strategy | Params | Behavior |
| --- | --- | --- |
| `UndercutLowest` | `undercutCents` | Cheapest active listing's net price minus `undercutCents`. |
| `LowestListing` | — | Match the cheapest active listing's net price exactly. |
| `Fixed` | `priceCents` | A fixed net price. |
| `HighestBuyOrder` | — | The highest active buy order, for an instant sale. |
| `Median` | — | The 24h median price from `priceoverview` (cached, rate-limited). |

All prices are **net** (what the seller receives), in cents. Steam fees are paid by the buyer on top.

## Commands

All commands require `Master` access. `!sellnow` and `!sellerstatus` accept a bot target (`!sellnow all`, `!sellnow BotName`).

| Command | Action |
| --- | --- |
| `!sellnow [Bot]` | Start a sell run immediately for the targeted bot(s). |
| `!sellerstatus [Bot]` | Report the current AutoSeller status for the targeted bot(s). |
| `!sellerdryrun on\|off` | Toggle the runtime DryRun override (takes precedence over the global config). |

## Triggers

1. **`OnBotFarmingFinished`** — primary. When ASF finishes card farming for a bot, AutoSeller sells the newly farmed drops.
2. **Backstop timer** — `RunIntervalMinutes` (default 60 min).
3. **`!sellnow`** — manual.

## Safety

- **DryRun defaults to `true`.** The first run only logs "would sell … at …¢" lines and performs no `sellitem` POST. Review the logged prices, then set `DryRun: false`.
- **Floors** (`GlobalMinPriceCents`, per-rule `MinPriceCents`, plus an absolute 1-cent minimum) prevent dumping items for nothing.
- **`ExpensiveConfirmCents`** keeps expensive items out of auto-sell (logs them instead), so a rare background or emoticon is never sold by accident.
- **`MaxListingsPerDay`** caps daily auto-activity to avoid drawing attention.
- **`Blacklist`** (global) and rule-level `Skip` keep named items off the market.
- Before each `sellitem`, the asset is re-checked — already-sold/transferred items are not listed.
- `sellitem` errors (rate-limit, session mismatch, Steam message) are logged loudly and retried; nothing is swallowed silently.

## Disclaimer

This plugin performs real, irreversible Community Market listings for items belonging to your Steam accounts. It comes with **no warranty** (see `LICENSE`). Start with `DryRun: true`, inspect the first run's log carefully, and only disable DryRun on a single cheap item once you are confident the resolved prices are sane.

## Build

```sh
./build.sh          # build for the ASF version pinned by the submodule
./build.sh 6.3.7.0  # build for a specific ASF tag
```

The script produces `out/AutoSeller.zip`, which contains `AutoSeller/AutoSeller.dll` — the layout ASF expects for the plugin directory.

## License

Apache License 2.0. See [`LICENSE`](LICENSE).