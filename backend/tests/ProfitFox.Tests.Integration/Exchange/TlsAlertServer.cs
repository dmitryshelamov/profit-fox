using System.Net;
using System.Net.Sockets;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     A server on a port of this machine that answers the first message of a TLS handshake with the fatal alert
///     <c>protocol_version</c> and closes — as a server of another TLS version or a middlebox on the way does (change
///     add-tinvest-accounts, third round of the review, finding 2). It shows no certificate at all, so the validation of the
///     bench is never asked.
/// </summary>
public sealed class TlsAlertServer : IAsyncDisposable
{
    // The record of an alert: the type 21, the version TLS 1.2, two bytes — fatal (2), protocol_version (70).
    private static readonly byte[] Alert = [0x15, 0x03, 0x03, 0x00, 0x02, 0x02, 0x46];

    private readonly TcpListener _listener = new TcpListener(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new CancellationTokenSource();
    private readonly Task _serving;
    private int _handshakes;

    private TlsAlertServer()
    {
        _listener.Start();
        Endpoint = $"https://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _serving = Serve();
    }

    /// <summary>
    ///     <c>https://localhost:{port}</c>, the address of the settings <c>TInvest:Endpoint</c> of a test.
    /// </summary>
    public string Endpoint { get; }

    /// <summary>
    ///     How many handshakes were refused.
    /// </summary>
    public int Handshakes => _handshakes;

    public static TlsAlertServer Start()
    {
        return new TlsAlertServer();
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _serving;
        _stop.Dispose();
    }

    private async Task Serve()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                using TcpClient client = await _listener.AcceptTcpClientAsync(_stop.Token);
                NetworkStream stream = client.GetStream();
                // The hello of the client is read, so that the alert is an answer to it and not a reset of the connection.
                _ = await stream.ReadAsync(new byte[4096], _stop.Token);
                await stream.WriteAsync(Alert, _stop.Token);
                Interlocked.Increment(ref _handshakes);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or IOException or ObjectDisposedException)
        {
            // The server is stopped, or the client left first.
        }
    }
}
