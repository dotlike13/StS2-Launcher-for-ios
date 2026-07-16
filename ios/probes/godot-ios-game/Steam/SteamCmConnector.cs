using SteamKit2;
using SteamKit2.Discovery;

namespace Sts2Apple.GodotIosGame.Steam;

// SteamKit normally downloads a CM list before its first connection. That
// discovery request can stall under iOS NativeAOT, so the iPhone launcher uses
// Valve's public Seoul WebSocket CM endpoints directly. Seattle is retained as
// a final regional fallback.
internal static class SteamCmConnector
{
    private static readonly string[] WebSocketEndpoints =
    [
        "cmp2-seo1.steamserver.net:443",
        "cmp1-seo1.steamserver.net:443",
        "cmp1-sea1.steamserver.net:443",
    ];

    public static async Task ConnectAsync(
        SteamClient client,
        ManualResetEventSlim connected,
        ManualResetEventSlim disconnected,
        Action<string> log,
        CancellationToken cancellationToken
    )
    {
        Exception? lastError = null;
        for (var index = 0; index < WebSocketEndpoints.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            connected.Reset();
            disconnected.Reset();
            var endpoint = WebSocketEndpoints[index];
            log($"Steam 서울 서버 연결 시도 {index + 1}/{WebSocketEndpoints.Length}: {endpoint}");

            try
            {
                // LongRunning avoids depending on the iOS ThreadPool worker that
                // ClientWebSocket may already be occupying.
                await Task.Factory.StartNew(
                    () => client.Connect(ServerRecord.CreateWebSocketServer(endpoint)),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default
                ).ConfigureAwait(false);

                var outcome = await Task.Factory.StartNew(
                    () => WaitForOutcome(connected, disconnected, cancellationToken),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default
                ).ConfigureAwait(false);
                if (outcome == ConnectOutcome.Connected)
                    return;

                lastError = new IOException(
                    outcome == ConnectOutcome.Disconnected
                        ? $"Steam 서버가 연결을 거부했습니다: {endpoint}"
                        : $"Steam 서버 연결 시간이 초과되었습니다: {endpoint}"
                );
                log(lastError.Message);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                lastError = exception;
                log($"Steam 서버 연결 오류 ({endpoint}): {exception.Message}");
            }

            try { client.Disconnect(); } catch { }
        }

        throw new TimeoutException(
            "Steam 서울 서버 2개와 예비 서버 모두 연결하지 못했습니다.",
            lastError
        );
    }

    private static ConnectOutcome WaitForOutcome(
        ManualResetEventSlim connected,
        ManualResetEventSlim disconnected,
        CancellationToken cancellationToken
    )
    {
        var deadline = Environment.TickCount64 + 8_000;
        while (Environment.TickCount64 < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (connected.IsSet)
                return ConnectOutcome.Connected;
            if (disconnected.IsSet)
                return ConnectOutcome.Disconnected;
            Thread.Sleep(50);
        }

        return connected.IsSet ? ConnectOutcome.Connected : ConnectOutcome.TimedOut;
    }

    private enum ConnectOutcome
    {
        Connected,
        Disconnected,
        TimedOut,
    }
}
