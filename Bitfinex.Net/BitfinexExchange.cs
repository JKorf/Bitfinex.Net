using Bitfinex.Net.Converters;
using CryptoExchange.Net.Converters;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.RateLimiting;
using CryptoExchange.Net.RateLimiting.Filters;
using CryptoExchange.Net.RateLimiting.Guards;
using CryptoExchange.Net.RateLimiting.Interfaces;
using CryptoExchange.Net.SharedApis;
using System;

namespace Bitfinex.Net
{
    /// <summary>
    /// Bitfinex exchange information and configuration
    /// </summary>
    public static class BitfinexExchange
    {
        /// <summary>
        /// Platform metadata
        /// </summary>
        public static PlatformInfo Metadata { get; } = new PlatformInfo(
                "Bitfinex",
                "Bitfinex",
                "https://raw.githubusercontent.com/JKorf/Bitfinex.Net/master/Bitfinex.Net/Icon/icon.png",
                "https://www.bitfinex.com",
                ["https://docs.bitfinex.com/docs/introduction"],
                PlatformType.CryptoCurrencyExchange,
                CentralizationType.Centralized,
                BitfinexEnvironment.All
                );

        /// <summary>
        /// Exchange name
        /// </summary>
        public static string ExchangeName => "Bitfinex";

        /// <summary>
        /// Exchange name
        /// </summary>
        public static string DisplayName => "Bitfinex";

        /// <summary>
        /// Url to exchange image
        /// </summary>
        public static string ImageUrl { get; } = "https://raw.githubusercontent.com/JKorf/Bitfinex.Net/master/Bitfinex.Net/Icon/icon.png";

        /// <summary>
        /// Url to the main website
        /// </summary>
        public static string Url { get; } = "https://www.bitfinex.com";

        /// <summary>
        /// Urls to the API documentation
        /// </summary>
        public static string[] ApiDocsUrl { get; } = new[] {
            "https://docs.bitfinex.com/docs/introduction"
            };

        /// <summary>
        /// Type of exchange
        /// </summary>
        public static ExchangeType Type { get; } = ExchangeType.CEX;

        internal static JsonSerializerContext _serializerContext = JsonSerializerContextCache.GetOrCreate<BitfinexSourceGenerationContext>();
        internal static ParameterSerializationSettings _parameterSerializationSettings = new ParameterSerializationSettings
        {
            Sort = false,
            Decimal = DecimalSerialization.String
        };

        /// <summary>
        /// Format a base and quote asset to a Bitfinex recognized symbol 
        /// </summary>
        /// <param name="baseAsset">Base asset</param>
        /// <param name="quoteAsset">Quote asset</param>
        /// <param name="tradingMode">Trading mode</param>
        /// <param name="deliverTime">Delivery time for delivery futures</param>
        /// <returns></returns>
        public static string FormatSymbol(string baseAsset, string quoteAsset, TradingMode tradingMode, DateTime? deliverTime = null)
        {
            baseAsset = AssetAliases.CommonToExchangeName(baseAsset.ToUpperInvariant());
            quoteAsset = AssetAliases.CommonToExchangeName(quoteAsset.ToUpperInvariant());

            if (tradingMode == TradingMode.PerpetualLinear)
            {
                baseAsset = $"{baseAsset}F0";
                quoteAsset = $"{quoteAsset}F0";
            }

            if (baseAsset.Length != 3)
                return $"t{baseAsset}:{quoteAsset}";

            return $"t{baseAsset}{quoteAsset}";
        }

        /// <summary>
        /// Aliases for Bitfinex assets
        /// </summary>
        public static AssetAliasConfiguration AssetAliases { get; } = new AssetAliasConfiguration
        {
            Aliases = [
                new AssetAlias("UST", "USDT"),
                new AssetAlias("USTF0", "USDT"),

                new AssetAlias("UST", SharedSymbol.UsdOrStable.ToUpperInvariant(), AliasType.OnlyToExchange)
            ]
        };

        /// <summary>
        /// Rate limiter configuration for the Bitfinex API
        /// </summary>
        public static BitfinexRateLimiters RateLimiter { get; set; } = new BitfinexRateLimiters();

    }

    /// <summary>
    /// Rate limiter configuration for the Bitfinex API
    /// </summary>
    public class BitfinexRateLimiters
    {
        /// <summary>
        /// Event for when a rate limit is triggered
        /// </summary>
        public event Action<RateLimitEvent> RateLimitTriggered;

        /// <summary>
        /// Event when the rate limit is updated. Note that it's only updated when a request is send, so there are no specific updates when the current usage is decaying.
        /// </summary>
        public event Action<RateLimitUpdateEvent> RateLimitUpdated;

#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
        /// <summary>
        /// ctor
        /// </summary>
        public BitfinexRateLimiters()
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
        {
            Initialize();
        }

        /// <summary>
        /// Initialize the rate limits
        /// </summary>
        protected virtual void Initialize()
        {
            Overall = new RateLimitGate("Overall");
            RestConf = new RateLimitGate("Rest Config")
                .AddGuard(new RateLimitGuard(RateLimitGuard.PerHost, [], 90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding)); // 90 requests per minute shared by all /conf endpoints
            RestStats = new RateLimitGate("Rest Stats")
                .AddGuard(new RateLimitGuard(RateLimitGuard.PerHost, [], 15, TimeSpan.FromSeconds(60), RateLimitWindowType.FixedAfterFirst)); // 15 requests per minute shared by all /stats endpoints
            Websocket = new RateLimitGate("Websocket")
                                    .AddGuard(new RateLimitGuard(RateLimitGuard.PerHost, [new HostFilter("wss://api.bitfinex.com"), new LimitItemTypeFilter(RateLimitItemType.Connection)], 5, TimeSpan.FromSeconds(15), RateLimitWindowType.Sliding)) // Limit of 5 connection requests per 15 seconds
                                    .AddGuard(new RateLimitGuard(RateLimitGuard.PerHost, [new HostFilter("wss://api-pub.bitfinex.com"), new LimitItemTypeFilter(RateLimitItemType.Connection)], 20, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding)); // Limit of 20 connection requests per 60 seconds

            Overall.RateLimitTriggered += (x) => RateLimitTriggered?.Invoke(x);
            Overall.RateLimitUpdated += (x) => RateLimitUpdated?.Invoke(x);
            RestConf.RateLimitTriggered += (x) => RateLimitTriggered?.Invoke(x);
            RestConf.RateLimitUpdated += (x) => RateLimitUpdated?.Invoke(x);
            RestStats.RateLimitTriggered += (x) => RateLimitTriggered?.Invoke(x);
            RestStats.RateLimitUpdated += (x) => RateLimitUpdated?.Invoke(x);
            Websocket.RateLimitTriggered += (x) => RateLimitTriggered?.Invoke(x);
            Websocket.RateLimitUpdated += (x) => RateLimitUpdated?.Invoke(x);
        }


        internal IRateLimitGate Overall { get; private set; }
        internal IRateLimitGate RestConf { get; private set; }
        internal IRateLimitGate RestStats { get; private set; }
        internal IRateLimitGate Websocket { get; private set; }
    }
}
