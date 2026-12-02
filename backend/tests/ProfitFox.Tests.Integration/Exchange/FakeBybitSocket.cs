using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     The public socket of Bybit v5 on a local port for the live pair of the pilot of candidates (change
///     use-live-book-in-candidate-pilot, tasks 2.2 and 6.1): it answers <c>subscribe</c>, <c>unsubscribe</c> and <c>ping</c> as
///     Bybit does, keeps the topics of each connection, and sends what the test tells — a snapshot or a change of
///     <c>orderbook.50.{pair}</c>, a trade of <c>publicTrade.{pair}</c> — to the connections subscribed to it; it drops every
///     connection on the word of the test. Every message a client sent is recorded. Only the public socket: a request of a
///     key or of a private topic is recorded and refused.
/// </summary>
internal sealed class FakeBybitSocket : IAsyncDisposable
{
    private readonly Lock _gate = new Lock();
    private readonly List<Connection> _connections = [];
    private WebApplication _host = null!;

    private FakeBybitSocket()
    {
    }

    /// <summary>
    ///     The address of the socket, such as <c>ws://127.0.0.1:5123</c>, for <c>Bybit:SocketAddress</c>.
    /// </summary>
    public string Address { get; private set; } = "";

    /// <summary>
    ///     Every message a client sent, as its text.
    /// </summary>
    public List<string> Received { get; } = [];

    /// <summary>
    ///     How many connections were accepted.
    /// </summary>
    public int Accepted { get; private set; }

    /// <summary>
    ///     What the socket sends to a connection that has just subscribed to a topic, if anything.
    /// </summary>
    public Func<string, string?>? OnSubscribe { get; set; }

    public static async Task<FakeBybitSocket> Start()
    {
        var fake = new FakeBybitSocket();
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        WebApplication host = builder.Build();
        host.UseWebSockets();
        host.Run(fake.Accept);
        await host.StartAsync();
        int port = new Uri(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()).Port;
        fake._host = host;
        fake.Address = $"ws://127.0.0.1:{port}";
        return fake;
    }

    /// <summary>
    ///     Whether a live connection is subscribed to the topic.
    /// </summary>
    public bool Subscribed(string topic)
    {
        lock (_gate)
        {
            return _connections.Any(connection => connection.Topics.Contains(topic));
        }
    }

    /// <summary>
    ///     A snapshot of <c>orderbook.50.{pair}</c> with the update id <paramref name="update" />, made at <paramref name="at" />.
    /// </summary>
    public static string Snapshot(string symbol, long update, DateTimeOffset at, (decimal Price, decimal Size)[] bids, (decimal Price, decimal Size)[] asks)
    {
        return Book("snapshot", symbol, update, at, bids, asks);
    }

    /// <summary>
    ///     A change of <c>orderbook.50.{pair}</c>: a level of size zero is removed.
    /// </summary>
    public static string Delta(string symbol, long update, DateTimeOffset at, (decimal Price, decimal Size)[] bids, (decimal Price, decimal Size)[] asks)
    {
        return Book("delta", symbol, update, at, bids, asks);
    }

    /// <summary>
    ///     A message of <c>publicTrade.{pair}</c> with one trade.
    /// </summary>
    public static string Trade(string symbol, decimal price, decimal quantity, DateTimeOffset at, string id)
    {
        var message = new JsonObject
        {
            ["topic"] = $"publicTrade.{symbol}",
            ["type"] = "snapshot",
            ["ts"] = at.ToUnixTimeMilliseconds(),
            ["data"] = new JsonArray(new JsonObject
            {
                ["T"] = at.ToUnixTimeMilliseconds(),
                ["s"] = symbol,
                ["S"] = "Buy",
                ["v"] = Text(quantity),
                ["p"] = Text(price),
                ["L"] = "PlusTick",
                ["i"] = id,
                ["BT"] = false,
                ["RPI"] = false,
                ["seq"] = 1
            })
        };
        return message.ToJsonString();
    }

    /// <summary>
    ///     Sends the message to every connection subscribed to its topic.
    /// </summary>
    public async Task Send(string message)
    {
        string topic = JsonNode.Parse(message)!["topic"]!.GetValue<string>();
        List<Connection> connections;
        lock (_gate)
        {
            connections = [.. _connections.Where(connection => connection.Topics.Contains(topic))];
        }

        foreach (Connection connection in connections)
        {
            await connection.Send(message);
        }
    }

    /// <summary>
    ///     Drops every connection without a close: the clients see a lost connection and come back.
    /// </summary>
    public void Drop()
    {
        List<Connection> connections;
        lock (_gate)
        {
            connections = [.. _connections];
            _connections.Clear();
        }

        foreach (Connection connection in connections)
        {
            connection.Socket.Abort();
        }
    }

    public async ValueTask DisposeAsync()
    {
        Drop();
        await _host.StopAsync();
        await _host.DisposeAsync();
    }

    private static string Book(string type, string symbol, long update, DateTimeOffset at, (decimal Price, decimal Size)[] bids, (decimal Price, decimal Size)[] asks)
    {
        var message = new JsonObject
        {
            ["topic"] = $"orderbook.50.{symbol}",
            ["type"] = type,
            ["ts"] = at.ToUnixTimeMilliseconds(),
            ["data"] = new JsonObject
            {
                ["s"] = symbol,
                ["b"] = Levels(bids),
                ["a"] = Levels(asks),
                ["u"] = update,
                ["seq"] = update * 10
            },
            ["cts"] = at.ToUnixTimeMilliseconds()
        };
        return message.ToJsonString();
    }

    private static JsonArray Levels((decimal Price, decimal Size)[] levels)
    {
        return new JsonArray([.. levels.Select(level => (JsonNode)new JsonArray(Text(level.Price), Text(level.Size)))]);
    }

    private static string Text(decimal value)
    {
        return value.ToString(CultureInfo.InvariantCulture);
    }

    private async Task Accept(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        var connection = new Connection(socket);
        lock (_gate)
        {
            _connections.Add(connection);
            Accepted++;
        }

        byte[] buffer = new byte[64 * 1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                    break;
                }

                await Answer(connection, Encoding.UTF8.GetString(buffer, 0, result.Count));
            }
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // A dropped connection.
        }
        finally
        {
            lock (_gate)
            {
                _connections.Remove(connection);
            }
        }
    }

    private async Task Answer(Connection connection, string text)
    {
        lock (_gate)
        {
            Received.Add(text);
        }

        using var request = JsonDocument.Parse(text);
        string op = request.RootElement.TryGetProperty("op", out JsonElement value) ? value.GetString() ?? "" : "";
        string requestId = request.RootElement.TryGetProperty("req_id", out JsonElement id) ? id.GetString() ?? "" : "";
        string[] topics = request.RootElement.TryGetProperty("args", out JsonElement args) && args.ValueKind == JsonValueKind.Array
            ? [.. args.EnumerateArray().Select(arg => arg.ToString())]
            : [];
        bool publicTopics = topics.All(topic => topic.StartsWith("orderbook.", StringComparison.Ordinal) || topic.StartsWith("publicTrade.", StringComparison.Ordinal) || topic.StartsWith("tickers.", StringComparison.Ordinal));
        bool success = op switch
        {
            "subscribe" => publicTopics,
            "unsubscribe" => true,
            "ping" => true,
            _ => false
        };
        var answer = new JsonObject
        {
            ["success"] = success,
            ["ret_msg"] = op == "ping" ? "pong" : success ? "" : "refused by the fake",
            ["conn_id"] = "fake",
            ["req_id"] = requestId,
            ["op"] = op
        };
        if (success && op == "subscribe")
        {
            lock (_gate)
            {
                connection.Topics.UnionWith(topics);
            }
        }
        else if (op == "unsubscribe")
        {
            lock (_gate)
            {
                connection.Topics.ExceptWith(topics);
            }
        }

        await connection.Send(answer.ToJsonString());
        if (success && op == "subscribe" && OnSubscribe is { } send)
        {
            foreach (string topic in topics)
            {
                if (send(topic) is { } message)
                {
                    await connection.Send(message);
                }
            }
        }
    }

    private sealed class Connection(WebSocket socket)
    {
        private readonly SemaphoreSlim _sending = new SemaphoreSlim(1, 1);

        public WebSocket Socket { get; } = socket;

        public HashSet<string> Topics { get; } = new HashSet<string>(StringComparer.Ordinal);

        public async Task Send(string message)
        {
            await _sending.WaitAsync();
            try
            {
                if (Socket.State == WebSocketState.Open)
                {
                    await Socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, CancellationToken.None);
                }
            }
            catch (Exception exception) when (exception is WebSocketException or ObjectDisposedException)
            {
                // A dropped connection.
            }
            finally
            {
                _sending.Release();
            }
        }
    }
}
