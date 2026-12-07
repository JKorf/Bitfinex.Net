using Bitfinex.Net.Enums;
using Bitfinex.Net.Interfaces.Clients.ExchangeApi;
using Bitfinex.Net.Objects.Models;
using CryptoExchange.Net;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Objects.Sockets;
using CryptoExchange.Net.SharedApis;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace Bitfinex.Net.Clients.ExchangeApi
{
    internal partial class BitfinexSocketClientExchangeSharedApi
    {
        #region Subscribe To Balance Updates

        public SubscribeBalanceOptions SubscribeBalanceOptions { get; } = new SubscribeBalanceOptions(_exchangeName, false);
        public async Task<WebSocketResult<UpdateSubscription>> SubscribeToBalanceUpdatesAsync(SubscribeBalancesRequest request, Action<DataEvent<SharedBalance[]>> handler, CancellationToken ct)
        {
            var validationError = SubscribeBalanceOptions.ValidateRequest(request, this);
            if (validationError != null)
                return WebSocketResult.Fail<UpdateSubscription>(Exchange, validationError);

            var result = await _api.SubscribeToUserUpdatesAsync(
                walletHandler: update => {
                    if (update.UpdateType == SocketUpdateType.Snapshot)
                        return;

                    // Spot and futures balances are mixed
                    // If requested spot; only push spot. Same for futures
                    // If requested all; push both spot and futures. Need to be in 2 updates to seperate the type

                    IEnumerable<BitfinexWallet> resultData = update.Data;
                    if (request.TradingMode == TradingMode.PerpetualLinear)
                        resultData = resultData.Where(x => x.Type == WalletType.Margin);
                    else if (request.TradingMode != null)
                        resultData = resultData.Where(x => x.Type == WalletType.Exchange);

                    if (!resultData.Any())
                        return;

                    var grouped = resultData.GroupBy(x => x.Type);
                    foreach (var group in grouped)
                    {
                        var tradingMode = group.Key == WalletType.Exchange ? TradingMode.Spot : TradingMode.PerpetualLinear;
                        handler(update.ToType<SharedBalance[]>(group.Select(x =>
                            new SharedBalance(
                                tradingMode,
                                BitfinexExchange.AssetAliases.ExchangeToCommonName(x.Asset),
                                x.Available ?? x.Total,
                                x.Total)).ToArray()));
                    }
                },
                ct: ct).ConfigureAwait(false);

            return result;
        }

        #endregion
    }
}
