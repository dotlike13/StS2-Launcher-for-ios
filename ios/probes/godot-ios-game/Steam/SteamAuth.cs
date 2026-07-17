using SteamKit2;
using SteamKit2.Authentication;

namespace Sts2Apple.GodotIosGame.Steam;

internal sealed record SteamAuthResult(string AccountName, string RefreshToken, string GuardData);

// Adapted from Ekyso/StS2-Launcher (MIT). The password exists only for the
// duration of this interactive authentication request and is never persisted.
internal sealed class SteamAuth : IDisposable
{
    private SteamClient? _client;
    private CallbackManager? _callbacks;
    private readonly ManualResetEventSlim _connected = new(false);
    private readonly ManualResetEventSlim _disconnected = new(false);
    private readonly Action<string, string> _steamKitDebugListener;
    private Task<ClientState>? _initializationTask;
    private Thread? _callbackThread;
    private volatile bool _callbackRunning;
    private CancellationToken _authenticationCancellationToken;
    private bool _debugListenerRegistered;
    private bool _disposed;

    public Func<bool, Task<string>>? CodeProvider { get; set; }
    public Action<string>? Log { get; set; }
    public Action<string>? DiagnosticLog { get; set; }
    public volatile bool NeedsReconnectForAuth;

    public SteamAuth()
    {
        _steamKitDebugListener = (category, message) =>
            DiagnosticLog?.Invoke($"SteamKit [{category}] {message}");
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (_client is not null)
            return;

        WriteLog("Steam 인증 구성 요소를 초기화하는 중입니다…");
        _initializationTask ??= Task.Factory.StartNew(
            () =>
            {
                var client = SteamClientFactory.Create(
                    "auth",
                    message => DiagnosticLog?.Invoke(message)
                );
                return new ClientState(client, new CallbackManager(client));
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
                "Steam 인증 구성 요소 초기화가 20초 안에 끝나지 않았습니다.",
                exception
            );
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        _client = state.Client;
        _callbacks = state.CallbackManager;
        DebugLog.Enabled = true;
        DebugLog.AddListener(_steamKitDebugListener);
        _debugListenerRegistered = true;
        _callbacks.Subscribe<SteamClient.ConnectedCallback>(_ =>
        {
            WriteLog("Steam 서버에 연결되었습니다.");
            _connected.Set();
        });
        _callbacks.Subscribe<SteamClient.DisconnectedCallback>(callback =>
        {
            _disconnected.Set();
            if (!callback.UserInitiated)
            {
                NeedsReconnectForAuth = true;
                WriteLog("인증 중 연결이 끊어졌습니다. 코드 제출 시 다시 연결합니다.");
            }
        });
        WriteLog("Steam 인증 구성 요소를 초기화했습니다.");
    }

    public async Task<SteamAuthResult> LoginAsync(
        string username,
        string password,
        string? guardData,
        CancellationToken cancellationToken = default
    )
    {
        _authenticationCancellationToken = cancellationToken;
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        await ConnectAsync(cancellationToken).ConfigureAwait(false);
        WriteLog($"'{username}' 계정을 인증하는 중입니다…");

        var client = GetClient();
        var session = await client.Authentication.BeginAuthSessionViaCredentialsAsync(
            new AuthSessionDetails
            {
                Username = username,
                Password = password,
                DeviceFriendlyName = "StS2 iPhone Launcher",
                ClientOSType = EOSType.IOSUnknown,
                IsPersistentSession = true,
                GuardData = guardData,
                Authenticator = new Authenticator(this),
            }
        ).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
        AuthPollResult response;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                response = await session.PollingWaitForResultAsync(cancellationToken)
                    .ConfigureAwait(false);
                break;
            }
            catch (AsyncJobFailedException)
                when (attempt < 3 && (NeedsReconnectForAuth || !client.IsConnected))
            {
                WriteLog("Steam Guard 승인 대기 연결을 복구하는 중입니다…");
                await ReconnectForAuthAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        WriteLog($"'{response.AccountName}' 계정 인증에 성공했습니다.");
        return new SteamAuthResult(
            response.AccountName,
            response.RefreshToken,
            response.NewGuardData ?? guardData ?? string.Empty
        );
    }

    public async Task ReconnectForAuthAsync(CancellationToken cancellationToken = default)
    {
        NeedsReconnectForAuth = false;
        WriteLog("Steam 인증 서버에 다시 연결하는 중입니다…");
        await SteamCmConnector.ConnectAsync(
            GetClient(),
            _connected,
            _disconnected,
            WriteLog,
            cancellationToken
        ).ConfigureAwait(false);
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        if (_connected.IsSet)
            return;

        StartCallbackThread();
        WriteLog("Steam 서버에 연결하는 중입니다…");
        await SteamCmConnector.ConnectAsync(
            GetClient(),
            _connected,
            _disconnected,
            WriteLog,
            cancellationToken
        ).ConfigureAwait(false);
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
            Name = "Sts2AppleSteamAuth",
        };
        _callbackThread.Start();
    }

    private void WriteLog(string message)
    {
        Console.WriteLine($"[Sts2Apple/SteamAuth] {message}");
        Log?.Invoke(message);
    }

    private SteamClient GetClient() =>
        _client ?? throw new InvalidOperationException("Steam 인증 클라이언트가 초기화되지 않았습니다.");

    private CallbackManager GetCallbackManager() =>
        _callbacks ?? throw new InvalidOperationException("Steam 콜백 관리자가 초기화되지 않았습니다.");

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _callbackRunning = false;
        try { _client?.Disconnect(); } catch { }
        _callbackThread?.Join(2_000);
        if (_debugListenerRegistered)
            DebugLog.RemoveListener(_steamKitDebugListener);
        _connected.Dispose();
        _disconnected.Dispose();
    }

    private sealed record ClientState(SteamClient Client, CallbackManager CallbackManager);

    private sealed class Authenticator(SteamAuth owner) : IAuthenticator
    {
        public Task<string> GetDeviceCodeAsync(bool previousCodeWasIncorrect) =>
            RequestCode(previousCodeWasIncorrect, null);

        public Task<string> GetEmailCodeAsync(string email, bool previousCodeWasIncorrect) =>
            RequestCode(previousCodeWasIncorrect, email);

        public Task<bool> AcceptDeviceConfirmationAsync()
        {
            owner.WriteLog("Steam 모바일 앱의 로그인 승인을 기다립니다…");
            return Task.FromResult(true);
        }

        private async Task<string> RequestCode(bool previousCodeWasIncorrect, string? email)
        {
            owner.WriteLog(
                previousCodeWasIncorrect
                    ? "이전 Steam Guard 코드가 올바르지 않습니다."
                    : email is null
                        ? "Steam Guard 코드가 필요합니다."
                        : $"Steam Guard 코드가 {email} 주소로 전송되었습니다."
            );
            if (owner.CodeProvider is null)
                throw new InvalidOperationException("Steam Guard 코드 입력기가 준비되지 않았습니다.");

            var code = await owner.CodeProvider(previousCodeWasIncorrect).ConfigureAwait(false);
            if (owner.NeedsReconnectForAuth)
                await owner.ReconnectForAuthAsync(owner._authenticationCancellationToken)
                    .ConfigureAwait(false);
            return code;
        }
    }
}
