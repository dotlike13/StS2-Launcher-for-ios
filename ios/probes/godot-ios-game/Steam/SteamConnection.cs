using SteamKit2;
using SteamKit2.Internal;

namespace Sts2Apple.GodotIosGame.Steam;

internal sealed class SteamConnection : IDisposable
{
    private const uint AppId = 2868840;
    private readonly string _accountName;
    private readonly string _refreshToken;
    private SteamClient? _client;
    private CallbackManager? _callbacks;
    private SteamUser? _user;
    private SteamApps? _apps;
    private SteamUnifiedMessages? _unifiedMessages;
    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ManualResetEventSlim _transportConnected = new(false);
    private readonly ManualResetEventSlim _transportDisconnected = new(false);
    private Thread? _callbackThread;
    private Task<ClientState>? _initializationTask;
    private volatile bool _callbackRunning;
    private volatile bool _loggedOn;
    private TaskCompletionSource<bool>? _logonCompletion;
    private bool _disposed;

    public Action<string>? Log { get; set; }

    public SteamConnection(string accountName, string refreshToken)
    {
        _accountName = accountName;
        _refreshToken = refreshToken;
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (_client is not null)
            return;

        WriteLog("Steam 세션 구성 요소를 초기화하는 중입니다…");
        _initializationTask ??= Task.Factory.StartNew(
            () =>
            {
                var client = SteamClientFactory.CreateCloud(
                    "cloud",
                    message => Console.WriteLine($"[Sts2Apple/Steam] {message}")
                );
                var callbacks = new CallbackManager(client);
                var user = client.GetHandler<SteamUser>()
                    ?? throw new InvalidOperationException("SteamUser handler를 만들 수 없습니다.");
                var apps = client.GetHandler<SteamApps>()
                    ?? throw new InvalidOperationException("SteamApps handler를 만들 수 없습니다.");
                var unifiedMessages = client.GetHandler<SteamUnifiedMessages>()
                    ?? throw new InvalidOperationException(
                        "SteamUnifiedMessages handler를 만들 수 없습니다."
                    );
                unifiedMessages.CreateService<Cloud>();
                return new ClientState(client, callbacks, user, apps, unifiedMessages);
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );

        ClientState state;
        try
        {
            state = await _initializationTask
                .WaitAsync(TimeSpan.FromSeconds(20), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException(
                "Steam 세션 구성 요소 초기화가 20초 안에 끝나지 않았습니다.",
                exception
            );
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        _client = state.Client;
        _callbacks = state.CallbackManager;
        _user = state.User;
        _apps = state.Apps;
        _unifiedMessages = state.UnifiedMessages;

        _callbacks.Subscribe<SteamClient.ConnectedCallback>(_ =>
        {
            _transportConnected.Set();
            state.User.LogOn(new SteamUser.LogOnDetails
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
        WriteLog("Steam 세션 구성 요소를 초기화했습니다.");
    }

    public async Task<bool> VerifyOwnershipAsync(CancellationToken cancellationToken = default)
    {
        await EnsureConnectedAsync(cancellationToken).ConfigureAwait(false);
        var result = await GetApps().PICSGetAccessTokens(AppId, null).ToTask()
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
            var job = GetUnifiedMessages().SendMessage<TRequest, TResult>(
                $"Cloud.{method}#1",
                request
            );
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

            await InitializeAsync(cancellationToken).ConfigureAwait(false);
            WriteLog("저장 데이터용 Steam 세션을 연결하는 중입니다…");
            StartCallbackThread();
            _logonCompletion = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            await SteamCmConnector.ConnectAsync(
                GetClient(),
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
                GetCallbackManager().RunWaitCallbacks(TimeSpan.FromSeconds(1));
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

    private SteamClient GetClient() =>
        _client ?? throw new InvalidOperationException("Steam 세션 클라이언트가 초기화되지 않았습니다.");

    private CallbackManager GetCallbackManager() =>
        _callbacks ?? throw new InvalidOperationException("Steam 콜백 관리자가 초기화되지 않았습니다.");

    private SteamApps GetApps() =>
        _apps ?? throw new InvalidOperationException("SteamApps handler가 초기화되지 않았습니다.");

    private SteamUnifiedMessages GetUnifiedMessages() =>
        _unifiedMessages
        ?? throw new InvalidOperationException("SteamUnifiedMessages handler가 초기화되지 않았습니다.");

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _callbackRunning = false;
        try { _user?.LogOff(); } catch { }
        try { _client?.Disconnect(); } catch { }
        _callbackThread?.Join(2_000);
        _transportConnected.Dispose();
        _transportDisconnected.Dispose();
        _sendLock.Dispose();
        _connectLock.Dispose();
    }

    private sealed record ClientState(
        SteamClient Client,
        CallbackManager CallbackManager,
        SteamUser User,
        SteamApps Apps,
        SteamUnifiedMessages UnifiedMessages
    );
}
