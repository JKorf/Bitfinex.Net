using Bitfinex.Net.Objects.Internal;
using CryptoExchange.Net.Converters.SystemTextJson.MessageHandlers;
using System;
using System.Text.Json;

namespace Bitfinex.Net.Clients.MessageHandlers
{
    internal class BitfinexSocketMessageIdentifier : JsonSocketPreloadMessageHandler
    {
        public override JsonSerializerOptions Options { get; } = SerializerOptions.WithConverters(BitfinexExchange._serializerContext);

        protected override string? GetTypeIdentifier(JsonDocument document)
        {
            var type = document.RootElement.ValueKind;
            if (type == JsonValueKind.Array)
            {
                var id = document.RootElement[0].GetInt32().ToString();
                if (id.Equals("0", StringComparison.Ordinal))
                {
                    var topic = document.RootElement[1].GetString();
                    if (topic!.Equals("miu", StringComparison.Ordinal))
                    {
                        var marginType = document.RootElement[2][0].GetString();
                        return id + topic + marginType;
                    }

                    if (topic == "n" && document.RootElement.GetArrayLength() > 2)
                    {
                        var notification = document.RootElement[2];
                        if (notification.ValueKind != JsonValueKind.Array || notification.GetArrayLength() < 5 || notification[1].ValueKind != JsonValueKind.String)
                            return id + topic;

                        var eventName = notification[1].GetString();
                        if (eventName == "fon-req" || eventName == "oc_multi-req")
                            return BitfinexSocketQuery.GetIdentifier(eventName, null);

                        var data = notification[4];
                        var index = eventName == "on-req" ? 2 : 0;
                        if (eventName is "on-req" or "ou-req" or "oc-req" or "foc-req"
                            && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > index)
                            return BitfinexSocketQuery.GetIdentifier(eventName, data[index].ToString());
                    }

                    return id + topic;
                }

                var nodeType1 = document.RootElement[1].ValueKind;
                if (nodeType1 != JsonValueKind.Array)
                {
                    // Element 1 is not always a string; a live message can carry a JSON null here, and
                    // GetString() then returns null, so only genuine strings get the hb/cs test
                    if (nodeType1 == JsonValueKind.String)
                    {
                        var nodeValue1 = document.RootElement[1].GetString();
                        if (nodeValue1!.Equals("hb") || nodeValue1.Equals("cs"))
                            return id + nodeValue1;
                    }

                    if (document.RootElement.GetArrayLength() > 2)
                    {
                        var nodeTypeData = document.RootElement[2][0].ValueKind;
                        return nodeTypeData == JsonValueKind.Array ? id + "array" : id + "single";
                    }

                    return id + "single";
                }
                else
                {
                    if (document.RootElement[1].GetArrayLength() == 0)
                        return id + "array";

                    var nodeTypeData = document.RootElement[1][0].ValueKind;
                    return nodeTypeData == JsonValueKind.Array ? id + "array" : id + "single";
                }
            }

            var evnt = document.RootElement.GetProperty("event").GetString();
            if (string.Equals(evnt, "info", StringComparison.Ordinal))
                return "info";

            var channel = StringOrEmpty(document, "channel");
            var symbol = StringOrEmpty(document, "symbol");
            var prec = StringOrEmpty(document, "prec");
            var freq = StringOrEmpty(document, "freq");
            var len = StringOrEmpty(document, "len");
            var key = StringOrEmpty(document, "key");
            var chanId = string.Equals(evnt, "unsubscribed", StringComparison.Ordinal) ? StringOrEmpty(document, "chanId") : "";
            return chanId + evnt + channel + symbol + prec + freq + len + key;
        }
    }
}
