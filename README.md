<div align="center">

<h1>🤖 AutoSeller</h1>

<p>Sell-only ArchiSteamFarm plugin that lists Steam Community Market drops from bot inventories for bots with ASF-managed 2FA and batch-confirms the resulting listings.</p>

[![License](https://img.shields.io/badge/License-Apache--2.0-blue?style=for-the-badge&logo=apache&logoColor=white)](LICENSE)
[![.NET](https://img.shields.io/badge/.NET-10.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Host](https://img.shields.io/badge/ArchiSteamFarm-plugin-1B2838?style=for-the-badge&logo=steam&logoColor=white)](https://github.com/JustArchiNET/ArchiSteamFarm)
[![Scope](https://img.shields.io/badge/Scope-sell--only-2E7D32?style=for-the-badge)](#-what-it-does)
[![Version](https://img.shields.io/badge/Version-0.1.0.0-555555?style=for-the-badge)](https://github.com/4q4r/AutoSeller/releases)
[![Tests](https://img.shields.io/badge/Tests-none-B00020?style=for-the-badge)](#️-known-limitations)

<p><a href="#-what-it-does">What it does</a> · <a href="#-how-it-runs">How it runs</a> · <a href="#️-configuration">Configuration</a> · <a href="#-pricing-strategies">Pricing</a> · <a href="#-commands">Commands</a> · <a href="#-install-and-build">Install</a> · <a href="#️-known-limitations">Limitations</a></p>

</div>

## 📑 Table of Contents

- [What It Does](#-what-it-does)
- [How It Runs](#-how-it-runs)
- [Configuration](#️-configuration)
- [Pricing Strategies](#-pricing-strategies)
- [Commands](#-commands)
- [Safety Rails](#️-safety-rails)
- [Install and Build](#-install-and-build)
- [Project Layout](#️-project-layout)
- [Known Limitations](#️-known-limitations)
- [License](#-license)

## 🎯 What It Does

AutoSeller is an [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm) plugin. For each bot that opts in, it reads the bot's Steam Community inventory (app `753`, context `6`), matches every marketable asset against that bot's rules, resolves a net price in cents, walks a fixed set of safety gates, and posts a real listing to `/market/sellitem/`. At the end of a live run it accepts the pending Market-listing confirmations for that bot in one batch, which is why the bot's 2FA must be managed by ASF.

It is **sell-only**. It does not craft badges, turn items into gems, transfer inventory, buy anything, or cancel listings.

```mermaid
flowchart TD
    A[ASF loads AutoSeller] --> B[OnASFInit - read AutoSellerConfig]
    B --> C[OnBotInitModules per bot]
    C -->|EnableAutoSeller false| D[no handler]
    C -->|no ASF-managed 2FA| D
    C -->|both present| E[SellerHandler + backstop timer]
    E --> F{Trigger}
    F -->|OnBotFarmingFinished, farmedSomething true| G[RunSell]
    F -->|RunIntervalMinutes elapsed| G
    F -->|!sellnow| G
    G --> H[GetInventory 753 / 6]
    H --> I[first matching rule per asset]
    I --> J[resolve price, apply floors and caps]
    J -->|DryRun true| K[log would-sell line]
    J -->|DryRun false| L[POST /market/sellitem/]
    L --> M[batch accept MarketListing confirmations]
    K --> N[persist SellerCache]
    M --> N
```

The run order inside one pass is fixed: prune the persisted asset-ID set against the live inventory, then per asset check the per-run cap, the UTC daily cap, the already-listed set, marketability, the global name blacklist, the first matching rule, the price resolution, the absolute 1-cent minimum, the rule's price band, the effective floor with its `OnUnsellable` action, the expensive-item gate, and only then the POST. A successful POST adds the asset ID to the cache and sleeps `InterRequestDelaySeconds` before the next item.

## 🔄 How It Runs

The plugin type implements `IASF`, `IBotModules`, `IBotCardsFarmerInfo`, `IBotConnection`, `IBotCommand2`, and `IGitHubPluginUpdates`. Its lifecycle is entirely driven by ASF hooks:

| Hook | What AutoSeller does |
| :-- | :-- |
| `OnLoaded` | Logs that the plugin loaded. |
| `OnASFInit` | Reads `AutoSellerConfig` from ASF-level additional properties once, falling back to built-in defaults. Runs once per ASF process. |
| `OnBotInitModules` | Reads `EnableAutoSeller` and `AutoSellerRules` from the bot's JSON, removes any previous handler, and registers a new one when the bot is enabled and has an ASF-managed authenticator. |
| `OnBotFarmingFinished` | Starts a background sell run when `farmedSomething` is true. Fire-and-forget, so card farming is not blocked on the network pass. |
| `OnBotFarmingStarted` / `OnBotFarmingStopped` | No-ops. |
| `OnBotLoggedOn` | Resumes the bot's backstop timer after a reconnect. |
| `OnBotDisconnected` | Pauses, but does not destroy, the bot's handler so a transient Steam disconnect does not disable the plugin. |
| `OnBotCommand` | Routes `sellnow`, `sellerstatus`, and `sellerdryrun` to the command layer. |

Two consequences follow from this design. First, changing `AutoSellerConfig` does not take effect until ASF restarts, because `OnASFInit` runs once; per-bot settings do reload when ASF reloads that bot's config, because `OnBotInitModules` runs again and atomically swaps the handler. Second, runs for the same bot are serialized by a semaphore, so a farm-finished trigger, the backstop timer, and a manual `!sellnow` never overlap.

A bot is only active when **both** the per-bot `EnableAutoSeller` flag is true and `bot.HasMobileAuthenticator` is true. Failing either check removes the handler immediately, so disabling the flag does not wait for a restart.

## ⚙️ Configuration

### Global: `AutoSellerConfig`

Add an `AutoSellerConfig` object to ASF's global additional properties. These are the compiled defaults from `Config/GlobalConfig.cs`:

| Option | Type | Default | Meaning |
| :-- | :-- | :-- | :-- |
| `EnableAutoSeller` | bool | `false` | Declared in the model but never read by any code path. See [Known Limitations](#️-known-limitations). |
| `DryRun` | bool | `true` | When true, no `sellitem` POST is sent; the plugin only logs what it would sell. |
| `MaxListingsPerRun` | uint | `50` | Cap on listings created in one pass, across all rules, per bot. Dry-run proposals count toward it. |
| `MaxListingsPerDay` | uint | `200` | Cap per UTC day per bot, persisted in the cache. `0` blocks every listing for the day. |
| `PriceCacheTtlMinutes` | ushort | `60` | TTL for cached `priceoverview` responses. `0` disables caching. |
| `InterRequestDelaySeconds` | ushort | `3` | Additional delay after each successful `sellitem`, on top of ASF's own web limiter. |
| `GlobalMinPriceCents` | uint | `3` | Global net-price floor. An absolute 1-cent minimum is enforced regardless. |
| `ExpensiveConfirmCents` | uint | `100` | Items whose total value (unit price times amount) exceeds this are skipped with a warning. |
| `RunIntervalMinutes` | ushort | `60` | Backstop timer interval. `0` disables the timer; only farm-finished and `!sellnow` trigger runs. |
| `DefaultStrategy` | enum | `UndercutLowest` | Strategy for rules that do not set one. |
| `DefaultStrategyParams` | object | `{}` | Parameter fallback for rules that set none; missing keys default to `undercutCents` 1 and `priceCents` 0. |
| `Blacklist` | string set | `[]` | Glob patterns matched against `market_hash_name`; matches are never listed. |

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

### Per bot: `EnableAutoSeller` and `AutoSellerRules`

In the bot's own JSON:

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
    "OnUnsellable": "Skip"
  },
  {
    "Name": "boosters",
    "Match": { "Types": ["BoosterPack"] },
    "Strategy": "HighestBuyOrder",
    "MaxListings": 10
  }
]
```

Rules are evaluated in array order and the **first** match wins; asset types not covered by any rule are ignored rather than sold. A rule's `Match` supports:

| Field | Type | Behavior |
| :-- | :-- | :-- |
| `Types` | `EAssetType` set | Empty means any type. Values include `TradingCard`, `FoilTradingCard`, `BoosterPack`, `ProfileBackground`, `Emoticon`, `SteamGems`, `SaleItem`. |
| `AppIDs` | uint set | Whitelist of real app IDs. Empty or absent means any app. |
| `AppIDBlacklist` | uint set | Excluded real app IDs. |
| `MarketHashNames` | string set | Glob patterns; leading and trailing `*` are supported, matching is case-insensitive. |
| `MinPriceCents` / `MaxPriceCents` | uint | Applied after pricing, not during matching. |

Rule fields are `Name`, `Match`, `Strategy`, `Params`, `MinPriceCents`, `MaxListings`, and `OnUnsellable` (`Skip`, `SellAnyway`, `LogOnly`). One quirk: per-rule `MaxListings` counters are keyed by the rule's `Name`, so two rules that share a name share one budget; unnamed rules get an index-based key and do not collide.

## 💰 Pricing Strategies

Every resolved price is treated as **cents of the bot wallet's currency**, and the value posted to `sellitem` is the net amount the seller receives. Steam adds its fees on top for the buyer. No currency conversion happens anywhere in the plugin, and one strategy sidesteps the wallet currency entirely (see the note below the table).

| Strategy | Parameter | Resolution |
| :-- | :-- | :-- |
| `UndercutLowest` | `undercutCents` | Cheapest active listing's net minus the undercut, clamped to at least 1 cent. |
| `LowestListing` | none | Cheapest active listing's net exactly. |
| `Fixed` | `priceCents` | The configured net price. A value of 0 is rejected by the absolute minimum gate. |
| `HighestBuyOrder` | none | Top entry of the buy-order histogram, rounded away from zero. |
| `Median` | none | 24-hour median from `priceoverview`, cached for `PriceCacheTtlMinutes`. |

`UndercutLowest` and `LowestListing` read `/market/listings/<app>/<hash>/render/` and compute net as `converted_price - converted_fee - converted_publisher_fee`, skipping malformed entries where the fees exceed the price. `Median` parses Steam's currency-formatted string and caches it because `priceoverview` is limited to roughly 20 requests per minute and 1000 per day.

One real inconsistency: `HighestBuyOrder` requests `/market/itemordershistogram/` with a hard-coded `country=US&language=english&currency=1`, so it resolves **USD** cents while every other strategy and every configured floor is in wallet-currency cents. On a non-USD wallet the two scales are not comparable.

## 🕹️ Commands

All commands require `Master` access or higher. `sellnow` and `sellerstatus` accept a bot selector, including `all`.

| Command | Action |
| :-- | :-- |
| `!sellnow [Bot]` | Starts a live sell run immediately; the command returns before the run finishes. |
| `!sellerstatus [Bot]` | Reports whether the bot has a handler, its rule count, the effective dry-run value, and `DailyCount / MaxListingsPerDay`. |
| `!sellerdryrun on\|off` | Sets an in-memory dry-run override that takes precedence over `DryRun`. Lost on restart. |

## 🛡️ Safety Rails

- **Dry run is on by default.** The first run logs one `would sell` line per candidate and posts nothing. Dry-run proposals still consume the per-run cap, so a preview stops after `MaxListingsPerRun` items.
- **Three floors.** The absolute 1-cent minimum, `GlobalMinPriceCents`, and per-rule `MinPriceCents` are combined as `max(global, rule)`. Items below the floor are skipped unless the rule sets `OnUnsellable: SellAnyway`.
- **Expensive items are skipped, not queued.** `ExpensiveConfirmCents` compares the per-listing total value, so a large stack of a cheap item cannot slip through on a low unit price. Exceeding the threshold produces a warning and no listing; there is no manual confirmation queue despite the option name.
- **Daily cap is fail-safe at zero.** `MaxListingsPerDay: 0` blocks all listings for the day rather than meaning "unlimited".
- **Re-checks before each POST.** Assets are re-read from the live inventory, non-marketable assets are filtered, and the persisted listed-ID set is pruned against the live inventory so a sold, traded, or cancelled item can be listed again.
- **Confirmation scope is broader than this run.** The batch confirmation accepts every pending `MarketListing` confirmation for the bot, including listings created outside AutoSeller. That is deliberate per the code comment, but it is a real scope limit worth knowing.

## 📦 Install and Build

Prerequisites: the .NET 10 SDK, `git`, and `7z` for packaging. The repository carries a private build-time submodule (`.gitmodules` points at `JustArchiNET/ArchiSteamFarm`) pinned at commit `a8996a1f0689510a8c4e1f6744e5d08b2d6ac5b2`; the plugin cannot compile without it.

```sh
git clone --recurse-submodules https://github.com/4q4r/AutoSeller.git
cd AutoSeller
./build.sh            # build against the pinned submodule
./build.sh 6.3.7.0    # move the submodule to a tag first
```

`build.sh` runs `dotnet publish AutoSeller -c Release -f net10.0 -o out/generic /p:LinkDuringPublish=false`, copies `AutoSeller.dll` into `out/AutoSeller/`, and produces `out/AutoSeller.zip`. Unzip it under `<ASF>/plugins/` so the final path is `<ASF>/plugins/AutoSeller/AutoSeller.dll`, then restart ASF. ASF's plugin auto-update is wired through `IGitHubPluginUpdates` with `RepositoryName` set to `4q4r/AutoSeller` and the assembly version as the tag.

Contributors should keep the trimming constraint in mind: ASF's OS-specific `latest` image cuts `System.Text.CompositeFormat` from the runtime, so the plugin caches plain strings and suppresses CA1863 on purpose. Switching that cache back to `CompositeFormat` throws `TypeLoadException` at plugin init.

## 🗂️ Project Layout

```text
AutoSeller/
├── AutoSeller.slnx                   # solution: plugin project + ASF submodule project
├── Directory.Build.props             # version 0.1.0.0, plugin metadata, trim-safe NoWarn set
├── Directory.Packages.props          # package versions imported from the ASF submodule
├── build.sh                          # publish, stage and zip the plugin for ASF
├── .gitmodules                       # JustArchiNET/ArchiSteamFarm, build-time only
└── AutoSeller/
    ├── AutoSeller.cs                 # IPlugin entry: ASF and bot lifecycle hooks
    ├── Commands.cs                   # sellnow, sellerstatus, sellerdryrun routing
    ├── Config/
    │   ├── GlobalConfig.cs           # AutoSellerConfig model, pricing and floor enums
    │   └── SellRule.cs               # per-bot rules and the item matcher
    ├── Data/
    │   └── SellerCache.cs            # per-bot JSON cache: listed asset IDs, UTC daily count
    ├── Engine/
    │   ├── SellEngine.cs             # one pass: inventory, matching, gates, listing
    │   ├── PricingService.cs         # five strategies and the priceoverview cache
    │   └── ConfirmationService.cs    # one batch accept of MarketListing confirmations
    ├── Handlers/
    │   └── SellerHandler.cs          # per-bot handler, backstop timer, run serialization
    ├── Localization/
    │   ├── Formats.cs                # cached plain format strings, trim-safe
    │   └── Strings.resx              # 26 English resources, no satellites
    └── Web/
        └── MarketRequest.cs          # sellitem, render, priceoverview, itemordershistogram
```

The runtime cache lives next to the bot's other ASF data as `<BotName>_AutoSeller.db`.

## ⚠️ Known Limitations

- **The global `EnableAutoSeller` switch is dead code.** `GlobalConfig.EnableAutoSeller` is deserialized and documented as a master switch, but no code reads it. Only the per-bot flag enables a bot.
- **`HighestBuyOrder` mixes currencies.** It hard-codes `currency=1` (USD) in the histogram request and returns those cents as if they were wallet cents.
- **`ExpensiveConfirmCents` does not confirm.** It skips and logs; there is no review queue and no later manual step implemented in the plugin.
- **Rule budgets share names.** Per-rule `MaxListings` accounting is keyed by `Name`; duplicate names share a counter.
- **A corrupt cache resets limits.** `SellerCache.CreateOrLoad` falls back to a fresh cache on any read failure, which clears the UTC daily counter and the listed-ID set. That is fail-open on read for a money feature.
- **The dry-run override is volatile.** `!sellerdryrun off` lives in memory only and disappears on restart.
- **No tests, no CI.** The repository ships no test project and no workflow files; `dotnet build` is the only automated gate.
- **Confirmation is bot-wide.** The batch call accepts all pending MarketListing confirmations for the bot, not only those created in the current run.
- **Global config needs a restart.** `AutoSellerConfig` is read once in `OnASFInit`; only per-bot rules reload with ASF's config watcher.

## 📄 License

Apache License 2.0. See [`LICENSE`](LICENSE) for the full text. The plugin performs real, irreversible market listings on the operator's own Steam accounts and comes with no warranty.
