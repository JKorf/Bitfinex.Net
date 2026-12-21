using Bitfinex.Net.Clients.MessageHandlers;
using Bitfinex.Net.Enums;
using Bitfinex.Net.Interfaces.Clients.ExchangeApi;
using Bitfinex.Net.Objects.Internal;
using Bitfinex.Net.Objects.Models;
using Bitfinex.Net.Objects.Models.Socket;
using Bitfinex.Net.Objects.Options;
using Bitfinex.Net.Objects.Sockets;
using Bitfinex.Net.Objects.Sockets.Queries;
using Bitfinex.Net.Objects.Sockets.Subscriptions;
using CryptoExchange.Net;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Clients;
using CryptoExchange.Net.Converters.MessageParsing;
using CryptoExchange.Net.Converters.MessageParsing.DynamicConverters;
using CryptoExchange.Net.Interfaces;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Errors;
using CryptoExchange.Net.Objects.Sockets;
using CryptoExchange.Net.SharedApis;
using CryptoExchange.Net.Sockets;
using CryptoExchange.Net.Sockets.Default;
using CryptoExchange.Net.Sockets.HighPerf;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Bitfinex.Net.Clients.ExchangeApi
{
    /// <inheritdoc cref="IBitfinexSocketClientExchangeApi" />
    internal partial class BitfinexSocketClientExchangeApi : SocketApiClient<BitfinexEnvironment, BitfinexAuthenticationProvider, BitfinexCredentials>, IBitfinexSocketClientExchangeApi
    {
        #region fields
        private readonly Lazy<BitfinexSocketClientExchangeSharedApi> _sharedApi;

        private readonly SemaphoreSlim _multiCancelLock = new(1, 1);
        private readonly SemaphoreSlim _fundingOfferLock = new(1, 1);

        private readonly Random _random = new Random();

        /// <inheritdoc />
        public new BitfinexSocketOptions ClientOptions => (BitfinexSocketOptions)base.ClientOptions;

        protected override ErrorMapping ErrorMapping => BitfinexErrors.Errors;

        private readonly string _baseAddressPrivate;

        #endregion

        #region ctor
        internal BitfinexSocketClientExchangeApi(ILoggerFactory? loggerFactory, BitfinexSocketOptions options) :
            base(loggerFactory, BitfinexExchange.ExchangeName, options.Environment.SocketPublicAddress, options, options.ExchangeOptions)
        {
            EnforceSequenceNumbers = true;

            _sharedApi = new(() => new BitfinexSocketClientExchangeSharedApi(this));

            AddSystemSubscription(new BitfinexInfoSubscription(_logger, options.OrderBookBulkUpdates));

            RateLimiter = BitfinexExchange.RateLimiter.Websocket;

            _baseAddressPrivate = options.Environment.SocketAddress;
        }
        #endregion

        /// <inheritdoc />
        protected override BitfinexAuthenticationProvider CreateAuthenticationProvider(BitfinexCredentials credentials)
            => new BitfinexAuthenticationProvider(credentials, ClientOptions.NonceProvider ?? new BitfinexNonceProvider());

        /// <inheritdoc />
        public override string FormatSymbol(string baseAsset, string quoteAsset, TradingMode tradingMode, DateTime? deliverTime = null)
                => BitfinexExchange.FormatSymbol(baseAsset, quoteAsset, tradingMode, deliverTime);

        public override ISocketMessageHandler CreateMessageConverter(WebSocketMessageType messageType) => new BitfinexSocketMessageIdentifier();

        /// <inheritdoc />
        protected override IMessageSerializer CreateSerializer() => new SystemTextJsonMessageSerializer(SerializerOptions.WithConverters(BitfinexExchange._serializerContext));
        public IBitfinexSocketClientExchangeApiShared SharedClient => _sharedApi.Value;
        public IBitfinexSocketClientExchangeSharedApi SharedApi => _sharedApi.Value;

        protected override bool HandleUnhandledMessage(SocketConnection connection, string typeIdentifier, ReadOnlySpan<byte> data)
        {
            // Due to the nature of the API it might be sending messages for a channel before we know which channel id it's gotten
            // This means we're not actually able to handle the message as we don't know what subscription it's for, but we still need to 
            // update the sequence number
            var doc = JsonDocument.Parse(data.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return false;

            int sequenceField;
            if (doc.RootElement[0].GetInt32() == 0)
            {
                // Messages on the authenticated channel carry two sequence numbers:
                // [0, TYPE, PAYLOAD, MESSAGE_SEQUENCE, ACCOUNT_SEQUENCE, TIMESTAMP]
                // Only MESSAGE_SEQUENCE increases by one per message, so that's the one to track. The second to last
                // field would be ACCOUNT_SEQUENCE, which only changes on account activity and is a much larger number.
                // Heartbeats have no payload, so their sequence number is one position earlier: [0, "hb", SEQUENCE, TIMESTAMP]
                var payloadKind = doc.RootElement[2].ValueKind;
                sequenceField = payloadKind == JsonValueKind.Array || payloadKind == JsonValueKind.Object ? 3 : 2;
            }
            else
            {
                // Public channel messages have a single sequence number in the second to last field
                sequenceField = doc.RootElement.GetArrayLength() - 2;
            }

            try
            {
                var sequenceValue = doc.RootElement[sequenceField].GetInt64();
                _logger.LogDebug($"Setting connection sequence number to {sequenceValue} for unhandled message");
                connection.UpdateSequenceNumber(sequenceValue);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToTickerUpdatesAsync(string symbol, Action<DataEvent<BitfinexStreamTicker>> handler, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexStreamTicker[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexStreamTicker>(Exchange, message.First(), receiveTime, originalData)
                        .WithStreamId("ticker")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexSubscription<
                BitfinexStreamTickerUpdate, 
                BitfinexStreamTickerArrayUpdate, 
                BitfinexStreamTicker>(
                _logger,
                this,
                "ticker",
                symbol,
                internalHandler);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToFundingTickerUpdatesAsync(string symbol, Action<DataEvent<BitfinexStreamFundingTicker>> handler, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexStreamFundingTicker[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexStreamFundingTicker>(Exchange, message.First(), receiveTime, originalData)
                        .WithStreamId("ticker")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexSubscription<
                BitfinexStreamFundingTickerUpdate, 
                BitfinexStreamFundingTickerArrayUpdate,
                BitfinexStreamFundingTicker>(
                _logger,
                this,
                "ticker",
                symbol,
                internalHandler);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToOrderBookUpdatesAsync(string symbol, Precision precision, Frequency frequency, int length, Action<DataEvent<BitfinexOrderBookEntry[]>> handler, Action<DataEvent<int>>? checksumHandler = null, CancellationToken ct = default)
        {
            length.ValidateIntValues(nameof(length), 1, 25, 100, 250);
            if (precision == Precision.R0)
                throw new ArgumentException("Invalid precision R0, use SubscribeToRawBookUpdatesAsync instead");

            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexOrderBookEntry[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexOrderBookEntry[]>(Exchange, message, receiveTime, originalData)
                        .WithStreamId("book")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                        .WithSequenceNumber(seq)
                    );
            });

            var subscription = new BitfinexBookSubscription<
                BitfinexOrderBookEntryUpdate,
                BitfinexOrderBookEntryArrayUpdate,
                BitfinexOrderBookEntry>(
                _logger,
                this,
                symbol,
                internalHandler,
                checksumHandler,
                precision, 
                frequency, 
                length);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToFundingOrderBookUpdatesAsync(string symbol, Precision precision, Frequency frequency, int length, Action<DataEvent<BitfinexOrderBookFundingEntry[]>> handler, Action<DataEvent<int>>? checksumHandler = null, CancellationToken ct = default)
        {
            length.ValidateIntValues(nameof(length), 1, 25, 100, 250);
            if (precision == Precision.R0)
                throw new ArgumentException("Invalid precision R0, use SubscribeToFundingRawOrderBookUpdatesAsync instead");

            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexOrderBookFundingEntry[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexOrderBookFundingEntry[]>(Exchange, message, receiveTime, originalData)
                        .WithStreamId("book")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexBookSubscription<
                BitfinexOrderBookFundingEntryUpdate,
                BitfinexOrderBookFundingEntryArrayUpdate,
                BitfinexOrderBookFundingEntry>(
                _logger,
                this,
                symbol,
                internalHandler,
                checksumHandler,
                precision, 
                frequency,
                length);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToRawOrderBookUpdatesAsync(string symbol, int limit, Action<DataEvent<BitfinexRawOrderBookEntry[]>> handler, Action<DataEvent<int>>? checksumHandler = null, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexRawOrderBookEntry[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexRawOrderBookEntry[]>(Exchange, message, receiveTime, originalData)
                        .WithStreamId("book")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexBookSubscription<
                BitfinexRawOrderBookEntryUpdate,
                BitfinexRawOrderBookEntryArrayUpdate,
                BitfinexRawOrderBookEntry>(
                _logger,
                this,
                symbol,
                internalHandler,
                checksumHandler,
                Precision.R0,
                Frequency.Realtime,
                limit);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToRawFundingOrderBookUpdatesAsync(string symbol, int limit, Action<DataEvent<BitfinexRawOrderBookFundingEntry[]>> handler, Action<DataEvent<int>>? checksumHandler = null, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexRawOrderBookFundingEntry[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexRawOrderBookFundingEntry[]>(Exchange, message, receiveTime, originalData)
                        .WithStreamId("book")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexBookSubscription<
                BitfinexRawOrderBookFundingEntryUpdate,
                BitfinexRawOrderBookFundingEntryArrayUpdate,
                BitfinexRawOrderBookFundingEntry>(
                _logger,
                this,
                symbol,
                internalHandler,
                checksumHandler,
                Precision.R0,
                Frequency.Realtime,
                limit);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToTradeUpdatesAsync(string symbol, Action<DataEvent<BitfinexTradeSimple[]>> handler, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexTradeSimple[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexTradeSimple[]>(Exchange, message, receiveTime, originalData)
                        .WithStreamId("trades")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexTradeSubscription(
                _logger,
                this,
                symbol,
                internalHandler);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToKlineUpdatesAsync(string symbol, KlineInterval interval, Action<DataEvent<BitfinexKline[]>> handler, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexKline[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexKline[]>(Exchange, message, receiveTime, originalData)
                        .WithStreamId("candles")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexSubscription<
                BitfinexKlineUpdate,
                BitfinexKlineArrayUpdate,
                BitfinexKline>(
                _logger,
                this,
                "candles",
                symbol,
                internalHandler,
                key: $"trade:{EnumConverter.GetString(interval)}:" + symbol,
                sendSymbol: false);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToLiquidationUpdatesAsync(Action<DataEvent<BitfinexLiquidation[]>> handler, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexLiquidation[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexLiquidation[]>(Exchange, message, receiveTime, originalData)
                        .WithStreamId("candles")
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexSubscription<
                BitfinexLiquidationUpdate,
                BitfinexLiquidationArrayUpdate,
                BitfinexLiquidation>(
                _logger,
                this,
                "status",
                null,
                internalHandler,
                key: $"liq:global");
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToDerivativesUpdatesAsync(string symbol, Action<DataEvent<BitfinexDerivativesStatusUpdate>> handler, CancellationToken ct = default)
        {
            var internalHandler = new Action<DateTime, string?, SocketUpdateType, BitfinexDerivativesStatusUpdate[], long, DateTime>((receiveTime, originalData, updateType, message, seq, timestamp) =>
            {
                handler?.Invoke(
                    new DataEvent<BitfinexDerivativesStatusUpdate>(Exchange, message.Single(), receiveTime, originalData)
                        .WithStreamId("candles")
                        .WithSymbol(symbol)
                        .WithUpdateType(updateType)
                        .WithDataTimestamp(timestamp, GetTimeOffset())
                    );
            });

            var subscription = new BitfinexSubscription<
                BitfinexDerivativesStatusUpdateUpdate,
                BitfinexDerivativesStatusUpdateArrayUpdate,
                BitfinexDerivativesStatusUpdate>(
                _logger,
                this,
                "status",
                null,
                internalHandler,
                key: $"deriv:" + symbol);
            return await SubscribeAsync(BaseAddress.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToUserUpdatesAsync(
             Action<DataEvent<BitfinexOrder[]>>? orderHandler = null,
             Action<DataEvent<BitfinexPosition[]>>? positionHandler = null,
             Action<DataEvent<BitfinexFundingOffer[]>>? fundingOfferHandler = null,
             Action<DataEvent<BitfinexFundingCredit[]>>? fundingCreditHandler = null,
             Action<DataEvent<BitfinexFunding[]>>? fundingLoanHandler = null,
             Action<DataEvent<BitfinexWallet[]>>? walletHandler = null,
             Action<DataEvent<BitfinexBalance>>? balanceHandler = null,
             Action<DataEvent<BitfinexTradeDetails>>? tradeHandler = null,
             Action<DataEvent<BitfinexFundingTrade>>? fundingTradeHandler = null,
             Action<DataEvent<BitfinexFundingInfo>>? fundingInfoHandler = null,
             Action<DataEvent<BitfinexMarginBase>>? marginBaseHandler = null,
             Action<DataEvent<BitfinexMarginSymbol>>? marginSymbolHandler = null,
             CancellationToken ct = default)
        {
            var subscription = new BitfinexUserSubscription(_logger, this, positionHandler, walletHandler, orderHandler, fundingOfferHandler, fundingCreditHandler, fundingLoanHandler, balanceHandler, tradeHandler, fundingTradeHandler, fundingInfoHandler, marginBaseHandler, marginSymbolHandler);
            return await SubscribeAsync(_baseAddressPrivate.AppendPath("ws/2"), subscription, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder>> PlaceOrderAsync(
            OrderSide side, 
            OrderType type,
            string symbol,
            decimal quantity,
            long? groupId = null, 
            long? clientOrderId = null, 
            decimal? price = null,
            decimal? priceTrailing = null, 
            decimal? priceAuxiliaryLimit = null,
            decimal? priceOcoStop = null,
            OrderFlags? flags = null, 
            int? leverage = null,
            DateTime? cancelTime = null,
            CancellationToken ct = default)
        {
            clientOrderId ??= GenerateClientOrderId();

            var query = new BitfinexSocketQuery(clientOrderId.Value.ToString(CultureInfo.InvariantCulture), BitfinexEventType.OrderNew, new BitfinexNewOrder
            {
                Amount = side == OrderSide.Buy ? quantity : -quantity,
                OrderType = type,
                Symbol = symbol,
                Price = price,
                ClientOrderId = clientOrderId,
                Flags = (int?)flags,
                GroupId = groupId,
                PriceAuxiliaryLimit = priceAuxiliaryLimit,
                PriceOCOStop = priceOcoStop,
                PriceTrailing = priceTrailing,
                Leverage = leverage,
                CancelAfter = cancelTime,
                Meta = new BitfinexMeta() { AffiliateCode = LibraryHelpers.GetClientReference(() => ClientOptions.AffiliateCode, Exchange) }
            });

            var result = await SendQueryAsync<BitfinexOrderNotificationEvent, BitfinexOrderNotification>(query, ct).ConfigureAwait(false);
            if (!result.Success)
                return QueryResult.Fail<BitfinexOrder>(result);

            return QueryResult.Ok(result, result.Data!.Data.Data);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder>> UpdateOrderAsync(
            long orderId, 
            decimal? price = null,
            decimal? quantity = null, 
            decimal? delta = null, 
            decimal? priceAuxiliaryLimit = null, 
            decimal? priceTrailing = null,
            OrderFlags? flags = null,
            CancellationToken ct = default)
        {
            var query = new BitfinexSocketQuery(orderId.ToString(CultureInfo.InvariantCulture), BitfinexEventType.OrderUpdate, new BitfinexUpdateOrder
            {
                OrderId = orderId,
                Amount = quantity,
                Price = price,
                Flags = flags,
                PriceAuxiliaryLimit = priceAuxiliaryLimit?.ToString(CultureInfo.InvariantCulture),
                PriceTrailing = priceTrailing?.ToString(CultureInfo.InvariantCulture)
            });

            var result = await SendQueryAsync<BitfinexOrderNotificationEvent, BitfinexOrderNotification>(query, ct).ConfigureAwait(false);
            if (!result.Success)
                return QueryResult.Fail<BitfinexOrder>(result);

            return QueryResult.Ok(result, result.Data.Data.Data);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder[]>> CancelAllOrdersAsync(CancellationToken ct = default)
        {
            var query = new BitfinexSocketQuery(null, BitfinexEventType.OrderCancelMulti, new BitfinexMultiCancel { All = true });
            var result = await SendQueryAsync<BitfinexOrdersNotificationEvent, BitfinexOrdersNotification>(query, ct).ConfigureAwait(false);
            if (!result.Success)
                return QueryResult.Fail<BitfinexOrder[]>(result);

            return QueryResult.Ok(result, result.Data.Data.Data);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder>> CancelOrderAsync(long orderId, CancellationToken ct = default)
        {
            var query = new BitfinexSocketQuery(orderId.ToString(CultureInfo.InvariantCulture), BitfinexEventType.OrderCancel, new Dictionary<string, long> { ["id"] = orderId });
            var result = await SendQueryAsync<BitfinexOrderNotificationEvent, BitfinexOrderNotification>(query, ct).ConfigureAwait(false);
            if (!result.Success)
                return QueryResult.Fail<BitfinexOrder>(result);

            return QueryResult.Ok(result, result.Data.Data.Data);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder[]>> CancelOrdersByGroupIdAsync(long groupOrderId, CancellationToken ct = default)
        {
            return await CancelOrdersAsync(null, null, new Dictionary<long, long?> { { groupOrderId, null } }, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder[]>> CancelOrdersByGroupIdsAsync(IEnumerable<long> groupOrderIds, CancellationToken ct = default)
        {
            groupOrderIds.ValidateNotNull(nameof(groupOrderIds));
            return await CancelOrdersAsync(null, null, groupOrderIds.ToDictionary(v => v, k => (long?)null), ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder[]>> CancelOrdersAsync(IEnumerable<long> orderIds, CancellationToken ct = default)
        {
            orderIds.ValidateNotNull(nameof(orderIds));
            return await CancelOrdersAsync(orderIds, null, null, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexOrder[]>> CancelOrdersByClientOrderIdsAsync(Dictionary<long, DateTime> clientOrderIds, CancellationToken ct = default)
        {
            return await CancelOrdersAsync(null, clientOrderIds, null, ct).ConfigureAwait(false);
        }

        private async Task<QueryResult<BitfinexOrder[]>> CancelOrdersAsync(IEnumerable<long>? orderIds = null, Dictionary<long, DateTime>? clientOrderIds = null, Dictionary<long, long?>? groupOrderIds = null, CancellationToken ct = default)
        {
            if (orderIds == null && clientOrderIds == null && groupOrderIds == null)
                throw new ArgumentException("Either orderIds, clientOrderIds or groupOrderIds should be provided");

            var cancelObject = new BitfinexMultiCancel { OrderIds = orderIds };
            if (clientOrderIds != null)
            {
                cancelObject.ClientIds = new object[clientOrderIds.Count][];
                for (var i = 0; i < cancelObject.ClientIds.Length; i++)
                {
                    cancelObject.ClientIds[i] = new object[]
                    {
                        clientOrderIds.ElementAt(i).Key,
                        clientOrderIds.ElementAt(i).Value.ToString("yyyy-MM-dd")
                    };
                }
            }
            if (groupOrderIds != null)
                cancelObject.GroupIds = new[] { groupOrderIds.Select(g => g.Key).ToArray() };

            var query = new BitfinexSocketQuery(null, BitfinexEventType.OrderCancelMulti, cancelObject);
            var result = await SendQueryAsync<BitfinexOrdersNotificationEvent, BitfinexOrdersNotification>(query, ct).ConfigureAwait(false);
            if (!result.Success)
                return QueryResult.Fail<BitfinexOrder[]>(result);

            return QueryResult.Ok(result, result.Data.Data.Data);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexFundingOffer>> SubmitFundingOfferAsync(
            FundingOfferType type,
            string symbol, 
            decimal quantity,
            decimal price, 
            int period, 
            int? flags = null,
            CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings)
            {
                { "type", EnumConverter.GetString(type) },
                { "symbol", symbol },
                { "amount", quantity },
                { "rate", price },
                { "period", period },
            };
            parameters.Add("flags", flags);

            var query = new BitfinexSocketQuery(null, BitfinexEventType.FundingOfferNew, parameters);
            var result = await SendQueryAsync<BitfinexFundingOfferNotificationEvent, BitfinexFundingOfferNotification>(query, ct).ConfigureAwait(false);
            if (!result.Success)
                return QueryResult.Fail<BitfinexFundingOffer>(result);

            return QueryResult.Ok(result, result.Data.Data.Data);
        }

        /// <inheritdoc />
        public async Task<QueryResult<BitfinexFundingOffer>> CancelFundingOfferAsync(long id, CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings)
            {
                { "id", id }
            };

            var query = new BitfinexSocketQuery(id.ToString(CultureInfo.InvariantCulture), BitfinexEventType.FundingOfferCancel, parameters);
            var result = await SendQueryAsync<BitfinexFundingOfferNotificationEvent, BitfinexFundingOfferNotification>(query, ct).ConfigureAwait(false);
            if (!result.Success)
                return QueryResult.Fail<BitfinexFundingOffer>(result);

            return QueryResult.Ok(result, result.Data.Data.Data);
        }

        private async Task<QueryResult<T>> SendQueryAsync<T, U>(BitfinexSocketQuery request, CancellationToken ct)
            where T : BitfinexSocketEvent<U> where U : BitfinexNotification
        {
            // These notifications don't echo a request id, so only allow one per operation at a time.
            var gate = request.QueryType switch
            {
                BitfinexEventType.OrderCancelMulti => _multiCancelLock,
                BitfinexEventType.FundingOfferNew => _fundingOfferLock,
                _ => null
            };

            if (gate != null)
            {
                try
                {
                    await gate.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return QueryResult.Fail<T>(Exchange, new CancellationRequestedError());
                }
            }

            try
            {
                return await QueryAsync(_baseAddressPrivate.AppendPath("ws/2"), new BitfinexQuery<T, U>(request), ct).ConfigureAwait(false);
            }
            finally
            {
                gate?.Release();
            }
        }

        private long GenerateClientOrderId()
        {
            var buffer = new byte[8];
            _random.NextBytes(buffer);
            return (long)Math.Round(Math.Abs(BitConverter.ToInt32(buffer, 0)) / 1000m);
        }
    }
}
