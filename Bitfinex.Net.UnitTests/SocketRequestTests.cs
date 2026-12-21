using Bitfinex.Net.Clients;
using Bitfinex.Net.Objects.Options;
using CryptoExchange.Net.Authentication;
using CryptoExchange.Net.Objects;
using CryptoExchange.Net.Testing;
using CryptoExchange.Net.Testing.Implementations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NUnit.Framework;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Bitfinex.Net.UnitTests
{
    [TestFixture]
    public class SocketRequestTests
    {
        private BitfinexSocketClient CreateClient()
        {
            var fact = new LoggerFactory();
            fact.AddProvider(new TraceLoggerProvider());
            var client = new BitfinexSocketClient(Options.Create(new BitfinexSocketOptions
            {
                RequestTimeout = TimeSpan.FromSeconds(1),
                ApiCredentials = new BitfinexCredentials("123", "456")
            }), fact);
            return client;
        }

        private static TestSocket ConfigureSocket(BitfinexSocketClient client, SemaphoreSlim sent)
        {
            var socket = TestHelpers.ConfigureSocketClient(client, BitfinexEnvironment.Live.SocketAddress + "/ws/2");
            socket.OnMessageSend += message =>
            {
                if (message.StartsWith("{"))
                    socket.InvokeMessage("""{"event":"auth","status":"OK","chanId":0,"userId":1}""");
                else
                    sent.Release();
            };
            return socket;
        }

        [TestCase("SUCCESS")]
        [TestCase("ERROR")]
        public async Task ConcurrentOrdersMatchTheirOwnNotifications(string status)
        {
            using var client = CreateClient();
            using var sent = new SemaphoreSlim(0);
            var socket = ConfigureSocket(client, sent);
            var api = client.ExchangeApi;
            var first = api.PlaceOrderAsync(Enums.OrderSide.Buy, Enums.OrderType.Limit, "tETHUSD", 1, clientOrderId: 11);
            var second = api.PlaceOrderAsync(Enums.OrderSide.Buy, Enums.OrderType.Limit, "tBTCUSD", 1, clientOrderId: 22);
            var cancel = api.CancelOrderAsync(11);
            for (var i = 0; i < 3; i++)
                Assert.That(await sent.WaitAsync(1000), Is.True);

            socket.InvokeMessage("""[0,"n",[1575291219660,"on-req",null,null,null,null,"ERROR","unknown"],1]""");
            socket.InvokeMessage($"""[0,"n",[1575291219660,"on-req",null,null,[102,null,22,"tBTCUSD"],null,"{status}","second"],2]""");
            socket.InvokeMessage("""[0,"n",[1575291219660,"oc-req",null,null,[11,null,33,"tETHUSD"],null,"SUCCESS","cancel"],3]""");
            socket.InvokeMessage("""[0,"n",[1575291219660,"on-req",null,null,[101,null,11,"tETHUSD"],null,"SUCCESS","first"],4]""");

            Assert.That((await first).Data.Id, Is.EqualTo(101));
            Assert.That((await cancel).Data.Id, Is.EqualTo(11));
            if (status == "SUCCESS")
                Assert.That((await second).Data.Id, Is.EqualTo(102));
            else
                Assert.That((await second).Error.Message, Does.Contain("second"));
        }

        [Test]
        public async Task MultiCancelRequestsAreSerialized()
        {
            using var client = CreateClient();
            using var sent = new SemaphoreSlim(0);
            var socket = ConfigureSocket(client, sent);
            var first = client.ExchangeApi.CancelAllOrdersAsync();
            Assert.That(await sent.WaitAsync(1000), Is.True);
            var second = client.ExchangeApi.CancelAllOrdersAsync();
            Assert.That(sent.CurrentCount, Is.Zero);

            socket.InvokeMessage("""[0,"n",[1575291219660,"oc_multi-req",null,null,[],null,"SUCCESS","first"],1]""");
            Assert.That((await first).Success, Is.True);
            Assert.That(await sent.WaitAsync(1000), Is.True);
            socket.InvokeMessage("""[0,"n",[1575291219661,"oc_multi-req",null,null,[],null,"ERROR","second"],2]""");
            Assert.That((await second).Error.Message, Does.Contain("second"));
        }

        [Test]
        public async Task LateCancellationReplyDoesNotCompleteAnotherRequest()
        {
            using var client = CreateClient();
            using var sent = new SemaphoreSlim(0);
            var socket = ConfigureSocket(client, sent);
            var first = client.ExchangeApi.CancelOrderAsync(11);
            Assert.That(await sent.WaitAsync(1000), Is.True);
            Assert.That((await first).Error, Is.TypeOf<TimeoutError>());

            var second = client.ExchangeApi.CancelOrderAsync(22);
            Assert.That(await sent.WaitAsync(1000), Is.True);
            socket.InvokeMessage("""[0,"n",[1575291219660,"oc-req",null,null,[11,null,1,"tETHUSD"],null,"SUCCESS","late"],1]""");
            socket.InvokeMessage("""[0,"n",[1575291219661,"oc-req",null,null,[22,null,2,"tETHUSD"],null,"SUCCESS","second"],2]""");
            Assert.That((await second).Data.Id, Is.EqualTo(22));
        }

        [Test]
        public async Task ValidateSpotAccountCalls()
        {
            var tester = new SocketRequestValidator<BitfinexSocketClient>("Socket/Spot");
            await tester.ValidateAsync(CreateClient(), client => client.ExchangeApi.PlaceOrderAsync(Enums.OrderSide.Buy, Enums.OrderType.Limit, "tETHUST", 1, clientOrderId: 1575287436979), "PlaceOrder", nestedJsonProperty: "2.4");
            await tester.ValidateAsync(CreateClient(), client => client.ExchangeApi.UpdateOrderAsync(1185815100), "UpdateOrder", nestedJsonProperty: "2.4");
            await tester.ValidateAsync(CreateClient(), client => client.ExchangeApi.CancelOrderAsync(1185815100), "CancelOrder", nestedJsonProperty: "2.4");
            await tester.ValidateAsync(CreateClient(), client => client.ExchangeApi.SubmitFundingOfferAsync(Enums.FundingOfferType.Limit, "tETHUSD", 1, 1, 1), "SubmitFundingOffer", nestedJsonProperty: "2.4");
            //await tester.ValidateAsync(CreateClient(), client => client.SpotApi.CancelFundingOfferAsync(123), "CancelFundingOffer", nestedJsonProperty: "2.4");

        }
    }
}
