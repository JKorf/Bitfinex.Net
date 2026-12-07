using Bitfinex.Net.Enums;
using CryptoExchange.Net;
using CryptoExchange.Net.Objects;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Bitfinex.Net.Objects.Models;
using CryptoExchange.Net.RateLimiting.Guards;
using Bitfinex.Net.Interfaces.Clients.ExchangeApi;

namespace Bitfinex.Net.Clients.ExchangeApi
{
    /// <inheritdoc />
    internal class BitfinexRestClientExchangeApiTrading : IBitfinexRestClientExchangeApiTrading
    {
        private static readonly RequestDefinitionCache _definitions = new();
        private readonly BitfinexRestClientExchangeApi _baseClient;

        internal BitfinexRestClientExchangeApiTrading(BitfinexRestClientExchangeApi baseClient)
        {
            _baseClient = baseClient;
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexOrder[]>> GetOpenOrdersAsync(
            string? symbol = null,
            IEnumerable<long>? orderIds = null,
            long? clientOrderId = null,
            DateTime? clientOrderIdDate = null,
            CancellationToken ct = default)
        {
            var url = "v2/auth/r/orders";
            if (symbol != null)
                url += "/" + symbol;

            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.AddRaw("id", orderIds);
            parameters.Add("cid", clientOrderId);
            parameters.Add("cid_date", clientOrderIdDate?.ToString("yyyy-MM-dd"));

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, url, BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexOrder[]>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexOrder[]>> GetClosedOrdersAsync(
            string? symbol = null,
            IEnumerable<long>? orderIds = null,
            DateTime? startTime = null, 
            DateTime? endTime = null,
            int? limit = null,
            CancellationToken ct = default)
        {
            limit?.ValidateIntBetween(nameof(limit), 1, 2500);

            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.Add("limit", limit?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("start", DateTimeConverter.ConvertToMilliseconds(startTime));
            parameters.Add("end", DateTimeConverter.ConvertToMilliseconds(endTime));
            parameters.AddRaw("id", orderIds);

            var url = string.IsNullOrEmpty(symbol)
                ? "/v2/auth/r/orders/hist" : $"v2/auth/r/orders/{symbol}/hist";
            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, url, BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexOrder[]>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexTradeDetails[]>> GetOrderTradesAsync(string symbol, long orderId, CancellationToken ct = default)
        {
            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, $"v2/auth/r/order/{symbol}:{orderId}/trades", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexTradeDetails[]>(request, null, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexTradeDetails[]>> GetUserTradesAsync(string? symbol = null, DateTime? startTime = null, DateTime? endTime = null, int? limit = null, CancellationToken ct = default)
        {
            limit?.ValidateIntBetween(nameof(limit), 1, 1000);

            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.Add("limit", limit?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("start", DateTimeConverter.ConvertToMilliseconds(startTime));
            parameters.Add("end", DateTimeConverter.ConvertToMilliseconds(endTime));

            var url = string.IsNullOrEmpty(symbol)
                ? "v2/auth/r/trades/hist" : $"v2/auth/r/trades/{symbol}/hist";
            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, url, BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexTradeDetails[]>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexWriteResultOrder>> PlaceOrderAsync(
            string symbol,
            OrderSide side,
            OrderType type,
            decimal quantity,
            decimal price,
            OrderFlags? flags = null,
            int? leverage = null,
            long? groupId = null,
            long? clientOrderId = null,
            decimal? priceTrailing = null,
            decimal? priceAuxLimit = null,
            decimal? priceOcoStop = null,
            DateTime? cancelTime = null,
            bool? protectSelfMatch = null,
            bool? visibleOnHit = null,
            CancellationToken ct = default)
        {
            if (side == OrderSide.Sell)
                quantity = -quantity;

            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings)
            {
                { "symbol", symbol },
                { "price", price.ToString(CultureInfo.InvariantCulture) },
                { "amount", quantity.ToString(CultureInfo.InvariantCulture) }
            };
            parameters.Add("type", type);
            parameters.Add("gid", groupId);
            parameters.Add("cid", clientOrderId);
            parameters.Add("flags", (int?)flags);
            parameters.Add("lev", leverage);
            parameters.Add("price_trailing", priceTrailing?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("price_aux_limit", priceAuxLimit?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("price_oco_stop", priceOcoStop?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("tif", cancelTime?.ToString("yyyy-MM-dd HH:mm:ss"));
            var metaParameters = new Dictionary<string, object?>()
            {
                { "aff_code" , LibraryHelpers.GetClientReference(() => _baseClient.ClientOptions.AffiliateCode, _baseClient.Exchange) }
            };
            if (protectSelfMatch != null)
                metaParameters.Add("protect_selfmatch", protectSelfMatch == true ? 1 : 0);
            if (visibleOnHit != null)
                metaParameters.Add("make_visible", visibleOnHit == true ? 1 : 0);

            parameters.Add("meta", metaParameters);

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/w/order/submit", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            var result = await _baseClient.SendAsync<BitfinexWriteResultOrders>(request, parameters, ct).ConfigureAwait(false);
            if (!result.Success)
                return HttpResult.Fail<BitfinexWriteResultOrder>(result);

            var orderData = result.Data.Data!.First();
            var output = new BitfinexWriteResultOrder()
            {
                Code = result.Data.Code,
                Id = orderData.Id,
                Status = result.Data.Status,
                Text = result.Data.Text,
                Timestamp = result.Data.Timestamp,
                Type = result.Data.Type,
                Data = orderData
            };

            return HttpResult.Ok(result, output);
        }


        /// <inheritdoc />
        public async Task<HttpResult<BitfinexWriteResultOrder>> UpdateOrderAsync(
            long orderId,
            decimal? price = null,
            decimal? quantity = null,
            decimal? delta = null,
            decimal? priceAuxiliaryLimit = null,
            decimal? priceTrailing = null,
            OrderFlags? flags = null,
            int? leverage = null,
            CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.Add("id", orderId);
            parameters.Add("amount", quantity?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("delta", delta?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("price", price?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("price_aux_limit", priceAuxiliaryLimit?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("price_trailing", priceTrailing?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("flags", (int?)flags);
            parameters.Add("lev", leverage);

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/w/order/update", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            var result = await _baseClient.SendAsync<BitfinexWriteResultOrder>(request, parameters, ct).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexWriteResultOrder>> CancelOrderAsync(long? orderId = null, long? clientOrderId = null, DateTime? clientOrderIdDate = null, CancellationToken ct = default)
        {
            if (orderId != null && clientOrderId != null)
                throw new ArgumentException("Either orderId or clientOrderId should be provided, not both");

            if (clientOrderId != null && clientOrderIdDate == null)
                throw new ArgumentException("The date of the order has to be provided if canceling by clientOrderId");

            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.Add("id", orderId);
            parameters.Add("cid", clientOrderId);
            parameters.Add("cid_date", clientOrderIdDate?.ToString("yyyy-MM-dd"));

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/w/order/cancel", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            var result = await _baseClient.SendAsync<BitfinexWriteResultOrder>(request, parameters, ct).ConfigureAwait(false);
            return result;
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexWriteResultOrders>> CancelOrdersAsync(IEnumerable<long>? orderIds = null, IEnumerable<long>? groupIds = null, Dictionary<long, DateTime>? clientOrderIds = null, bool? all = null, CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.AddRaw("id", orderIds);
            parameters.AddRaw("gid", groupIds);
            parameters.Add("all", all == true ? (bool?)true : null);
            if (clientOrderIds != null)
                parameters.Add("cid", clientOrderIds.ToDictionary(c => c.Key, c => c.Value.ToString("yyyy-MM-dd")));

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/w/order/cancel/multi", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexWriteResultOrders>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexPosition[]>> GetPositionHistoryAsync(DateTime? startTime = null, DateTime? endTime = null, int? limit = null, CancellationToken ct = default)
        {
            limit?.ValidateIntBetween(nameof(limit), 1, 50);
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.Add("limit", limit?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("start", DateTimeConverter.ConvertToMilliseconds(startTime));
            parameters.Add("end", DateTimeConverter.ConvertToMilliseconds(endTime));

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/r/positions/hist", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexPosition[]>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexWriteResultPosition>> ClaimPositionAsync(long id, decimal quantity, CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings)
            {
                { "id", id },
                { "amount", quantity.ToString(CultureInfo.InvariantCulture) }
            };
            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/w/position/claim", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexWriteResultPosition>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexWriteResultPositionBasic>> IncreasePositionAsync(string symbol, decimal quantity, CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings)
            {
                { "symbol", symbol },
                { "amount", quantity.ToString(CultureInfo.InvariantCulture) }
            };
            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/w/position/increase", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexWriteResultPositionBasic>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexIncreasePositionInfo>> GetIncreasePositionInfoAsync(string symbol, decimal quantity, CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings)
            {
                { "symbol", symbol },
                { "amount", quantity.ToString(CultureInfo.InvariantCulture) }
            };
            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/r/position/increase/info", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexIncreasePositionInfo>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexPosition[]>> GetPositionsAsync(CancellationToken ct = default)
        {
            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/r/positions", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexPosition[]>(request, null, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexPosition[]>> GetPositionSnapshotsAsync(DateTime? startTime = null, DateTime? endTime = null, int? limit = null, CancellationToken ct = default)
        {
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings);
            parameters.Add("limit", limit?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("start", DateTimeConverter.ConvertToMilliseconds(startTime));
            parameters.Add("end", DateTimeConverter.ConvertToMilliseconds(endTime));

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/r/positions/snap", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexPosition[]>(request, parameters, ct).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<HttpResult<BitfinexPosition[]>> GetPositionsByIdAsync(IEnumerable<string> ids, DateTime? startTime = null, DateTime? endTime = null, int? limit = null, CancellationToken ct = default)
        {
            ids.ValidateNotNull(nameof(ids));
            limit?.ValidateIntBetween(nameof(limit), 1, 250);
            var parameters = new Parameters(BitfinexExchange._parameterSerializationSettings)
            {
                { "id", ids }
            };
            parameters.Add("limit", limit?.ToString(CultureInfo.InvariantCulture));
            parameters.Add("start", DateTimeConverter.ConvertToMilliseconds(startTime));
            parameters.Add("end", DateTimeConverter.ConvertToMilliseconds(endTime));

            var request = _definitions.GetOrCreate(HttpMethod.Post, _baseClient.BaseAddress, "/v2/auth/r/positions/audit", BitfinexExchange.RateLimiter.Overall, 1, true,
                limitGuard: new SingleLimitGuard(90, TimeSpan.FromSeconds(60), RateLimitWindowType.Sliding));
            return await _baseClient.SendAsync<BitfinexPosition[]>(request, parameters, ct).ConfigureAwait(false);
        }
    }
}
