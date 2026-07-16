using SteamKit2;
using SteamKit2.Internal;

namespace Sts2Apple.GodotIosGame.Steam;

internal sealed class SteamConnection : IDisposable
{
    private const uint AppId = 2868840;
    private readonly string _accountName;
    private readonly string _refreshToken;
    private readonly SteamClient _client;
    private readonly CallbackManager _callbacks;
    private readonly SteamUser _user;
    private readonly SteamApps _apps;
    private readonly SteamUnifiedMessages _unifiedMessages;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ManualResetEventSlim _transportConnected = new(false);
    private readonly ManualResetEventSlim _transportDisconnected = new(false);
    private Thread? _callbackThread;
    private volatile bool _callbackRunning;
    private volatile bool _loggedOn;
    private TaskCompletionSource<bool>? _logonCompletion;
    private bool _disposed;

    public Action<string>? Log { get; set; }

    public SteamConnection(string accountName, string refreshToken)
    {
        _accountName = accountName;
        _refreshToken = refreshToken;

        var configuration = SteamConfiguration.Create(
            builder => builder.WithProtocolTypes(ProtocolTypes.WebSocket)
        );
        _client = new SteamClient(configuration);
        _callbacks = new CallbackManager(_client);
        _user = _client.GetHandler<SteamUser>()
            ?? throw new InvalidOperationException("SteamUser handler를 만들 수 없습니다.");
        _apps = _client.GetHandler<SteamApps>()
            ?? throw new InvalidOperationException("SteamApps handler를 만들 수 없습니다.");
        _unifiedMessages = _client.GetHandler<SteamUnifiedMessages>()
            ?? throw new InvalidOperationException("SteamUnifiedMessages handler를 만들 수 없습니다.");
        _unifiedMessages.CreateService<Cloud>();

        _callbacks.Subscribe<SteamClient.ConnectedCallback>(_ =>
        {
            _transportConnected.Set();
            _user.LogOn(new SteamUser.LogOnDetails
            {
                Username = _accountName,
                AccessToken = _refreshToken,
                ShouldRememberPassword = true,
            });
        });
        _callbacks.Subscribe<SteamUser.LoggedOnCallback>(callback =>
        {
            if (callback.Result == EResult.OK)
            {
                _loggedOn = true;
                _logonCompletion?.TrySetResult(true);
            }
            else
            {
                _logonCompletion?.TrySetException(
                    new InvalidOperationException($"Steam 로그인 실패: {callback.Result}")
                );
            }
        });
        _callbacks.Subscribe<SteamClient.DisconnectedCallback>(callback =>
        {
            _transportDisconnected.Set();
            _loggedOn = false;
            if (!callback.UserInitiated)
            {
                _logonCompletion?.TrySetException(
                    new IOException("Steam 서버 연결이 끊어졌습니다.")
                );
            }
        });
    }

    public async Task<bool> VerifyOwnershipAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        var result = await _apps.PICSGetAccessTokens(AppId, null).ToTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken)
            .ConfigureAwait(false);
        return result.AppTokens.ContainsKey(AppId);
    }

    public async Task<TResult> SendCloudAsync<TRequest, TResult>(
        string method,
        TRequest request,
        CancellationToken cancellationToken = default
    )
        where TRequest : ProtoBuf.IExtensible, new()
        where TResult : ProtoBuf.IExtensible, new()
    {
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var job = _unifiedMessages.SendMessage<TRequest, TResult>($"Cloud.{method}#1", request);
            var response = await job.ToTask()
                .WaitAsync(TimeSpan.FromSeconds(45), cancellationToken)
                .ConfigureAwait(false);
            if (response.Result != EResult.OK)
                throw new InvalidOperationException($"Steam Cloud {method} 실패: {response.Result}");
            return response.Body;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken cancellationToken)
    {
        if (_loggedOn)
            return;

        await _connectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loggedOn)
                return;

            WriteLog("저장 데이터용 Steam 세션을 연결하는 중입니다…");
            StartCallbackThread();
            _logonCompletion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            await SteamCmConnector.ConnectAsync(
                _client,
                _transportConnected,
                _transportDisconnected,
                WriteLog,
                cancellationToken
            ).ConfigureAwait(false);
            await _logonCompletion.Task
                .WaitAsync(TimeSpan.FromSeconds(20), cancellationToken)
                .ConfigureAwait(false);
            WriteLog("Steam 세션에 로그인했습니다.");
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private void StartCallbackThread()
    {
        if (_callbackThread?.IsAlive == true)
            return;

        _callbackRunning = true;
        _callbackThread = new Thread(() =>
        {
            while (_callbackRunning)
                _callbacks.RunWaitCallbacks(TimeSpan.FromSeconds(1));
        })
        {
            IsBackground = true,
            Name = "Sts2AppleSteamConnection",
        };
        _callbackThread.Start();
    }

    private void WriteLog(string message)
    {
        Console.WriteLine($"[Sts2Apple/Steam] {message}");
        Log?.Invoke(message);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _callbackRunning = false;
        try { _user.LogOff(); } catch { }
        try { _client.Disconnect(); } catch { }
        _callbackThread?.Join(2_000);
        _transportConnected.Dispose();
        _transportDisconnected.Dispose();
        _sendLock.Dispose();
        _connectLock.Dispose();
    }
}
