using System.Collections.Concurrent;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Saves;
using Sts2Apple.GodotIosGame.Steam;

namespace Sts2Apple.GodotIosGame;

public partial class Sts2AppleLauncherNode : Control
{
    private const int SafeAreaPadding = 12;
    private const int MaxPanelWidth = 2_100;

    private readonly ConcurrentQueue<Action> _mainThreadActions = new();
    private readonly Queue<string> _logLines = new();
    private readonly object _diagnosticLogLock = new();
    private VBoxContainer _loginSection = null!;
    private VBoxContainer _sessionSection = null!;
    private LineEdit _username = null!;
    private LineEdit _password = null!;
    private HBoxContainer _guardRow = null!;
    private LineEdit _guardCode = null!;
    private Button _guardButton = null!;
    private Button _loginButton = null!;
    private Button _downloadButton = null!;
    private Button _uploadButton = null!;
    private Button _logoutButton = null!;
    private Button _startButton = null!;
    private MarginContainer _outerMargin = null!;
    private PanelContainer _panel = null!;
    private Label _accountLabel = null!;
    private Label _statusLabel = null!;
    private RichTextLabel _logView = null!;
    private SteamCredentials? _credentials;
    private SteamAuth? _activeAuth;
    private CancellationTokenSource? _loginCancellation;
    private TaskCompletionSource<string>? _guardCodeCompletion;
    private bool _loginCancelRequested;
    private bool _busy;
    private bool _gameStarting;
    private CloudAction _armedAction;
    private long _armedUntil;
    private long _loginStartedAt;
    private int _lastElapsedSeconds = -1;
    private string _lastLoginProgress = string.Empty;
    private string _diagnosticLogPath = string.Empty;

    private enum CloudAction
    {
        None,
        Download,
        Upload,
    }

    public override void _EnterTree()
    {
        // NInputManager becomes ready while the launcher is visible. The normal game
        // startup initializes this first, so preserve that dependency while deferring
        // the rest of startup until the user presses the game button.
        if (SaveManager.Instance.SettingsSave is null)
            SaveManager.Instance.InitSettingsData();
    }

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        ZIndex = 4_096;
        MouseFilter = MouseFilterEnum.Stop;
        BuildInterface();
        GetViewport().SizeChanged += UpdateResponsiveLayout;
        UpdateResponsiveLayout();
        SetProcess(true);

        _diagnosticLogPath = ProjectSettings.GlobalizePath("user://steam-launcher.log");
        WriteDiagnostic($"=== launcher session {DateTimeOffset.Now:O} ===");

        _credentials = SteamCredentialStore.Load();
        UpdateSessionView();
        SetStatus(
            _credentials is null
                ? "Steam에 로그인하거나, 동기화 없이 바로 게임을 시작할 수 있습니다."
                : $"{_credentials.AccountName} 계정의 Steam 로그인 정보를 불러왔습니다.",
            success: _credentials is not null
        );
    }

    public override void _Process(double delta)
    {
        while (_mainThreadActions.TryDequeue(out var action))
            action();

        if (_loginCancellation is not null)
        {
            var elapsedSeconds = (int)((System.Environment.TickCount64 - _loginStartedAt) / 1_000);
            if (elapsedSeconds != _lastElapsedSeconds)
            {
                _lastElapsedSeconds = elapsedSeconds;
                _statusLabel.Text = $"{_lastLoginProgress} · {elapsedSeconds}초 경과";
            }
        }

        if (_armedAction != CloudAction.None && System.Environment.TickCount64 > _armedUntil)
            DisarmCloudAction();
    }

    public override void _ExitTree()
    {
        _loginCancelRequested = true;
        _loginCancellation?.Cancel();
        _guardCodeCompletion?.TrySetCanceled();
        _activeAuth?.Dispose();
        _activeAuth = null;
        GetViewport().SizeChanged -= UpdateResponsiveLayout;
    }

    private void BuildInterface()
    {
        var background = new ColorRect { Color = new Color("10151f") };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(background);

        _outerMargin = new MarginContainer();
        _outerMargin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_outerMargin);

        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _outerMargin.AddChild(scroll);

        var center = new CenterContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        scroll.AddChild(center);

        _panel = new PanelContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        _panel.AddThemeStyleboxOverride("panel", MakePanelStyle());
        center.AddChild(_panel);

        var contentMargin = new MarginContainer();
        contentMargin.AddThemeConstantOverride("margin_left", 30);
        contentMargin.AddThemeConstantOverride("margin_right", 30);
        contentMargin.AddThemeConstantOverride("margin_top", 20);
        contentMargin.AddThemeConstantOverride("margin_bottom", 20);
        _panel.AddChild(contentMargin);

        var content = new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        content.AddThemeConstantOverride("separation", 14);
        contentMargin.AddChild(content);

        content.AddChild(MakeLabel("Slay the Spire 2", 50, new Color("f4a45b"), centered: true));
        content.AddChild(MakeLabel("iPhone 개인용 런처", 28, new Color("f2dfc6"), centered: true));
        content.AddChild(MakeLabel(
            "Steam Cloud는 자동으로 덮어쓰지 않습니다. 아래의 받기/업로드 버튼을 직접 눌렀을 때만 동작합니다.",
            23,
            new Color("bbc5d6"),
            centered: true
        ));
        _statusLabel = MakeLabel(string.Empty, 25, new Color("e8d8b9"), centered: true);
        _statusLabel.CustomMinimumSize = new Vector2(0, 52);
        content.AddChild(_statusLabel);
        content.AddChild(new HSeparator());

        _loginSection = new VBoxContainer();
        _loginSection.AddThemeConstantOverride("separation", 12);
        _loginSection.AddChild(MakeLabel("Steam 로그인", 31, new Color("f2dfc6")));
        _username = MakeInput("Steam 계정 이름");
        _password = MakeInput("비밀번호", secret: true);
        _username.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _password.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var credentialRow = new HBoxContainer();
        credentialRow.AddThemeConstantOverride("separation", 14);
        credentialRow.AddChild(_username);
        credentialRow.AddChild(_password);
        _loginButton = MakeButton("Steam 로그인", new Color("2f73a9"));
        _loginButton.SizeFlagsStretchRatio = 1.2f;
        _loginButton.Pressed += LoginPressed;
        credentialRow.AddChild(_loginButton);
        _loginSection.AddChild(credentialRow);
        _loginSection.AddChild(MakeLabel(
            "비밀번호는 Steam 인증 요청에만 사용하며 저장하지 않습니다. 인증 성공 후 갱신 토큰만 이 iPhone의 Keychain에 보관합니다.",
            21,
            new Color("9eabc0")
        ));

        _guardRow = new HBoxContainer();
        _guardRow.AddThemeConstantOverride("separation", 14);
        _guardCode = MakeInput("Steam Guard 요청 시 여기에 코드 입력");
        _guardCode.Editable = false;
        _guardCode.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _guardCode.TextSubmitted += _ => SubmitGuardCode();
        _guardRow.AddChild(_guardCode);
        _guardButton = MakeButton("Guard 코드 제출", new Color("725a9f"));
        _guardButton.Disabled = true;
        _guardButton.Pressed += SubmitGuardCode;
        _guardRow.AddChild(_guardButton);
        _loginSection.AddChild(_guardRow);
        _loginSection.AddChild(MakeLabel(
            "Steam 앱 push 승인이 제공되면 코드 입력 없이 앱에서 승인하면 됩니다. Steam이 코드를 요구하는 경우에만 위 입력란이 활성화됩니다.",
            20,
            new Color("9eabc0")
        ));
        content.AddChild(_loginSection);

        _sessionSection = new VBoxContainer();
        _sessionSection.AddThemeConstantOverride("separation", 12);
        _accountLabel = MakeLabel(string.Empty, 30, new Color("7fd69b"));
        _accountLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var accountRow = new HBoxContainer();
        accountRow.AddThemeConstantOverride("separation", 14);
        accountRow.AddChild(_accountLabel);
        _logoutButton = MakeButton("Steam 로그아웃", new Color("5b6070"));
        _logoutButton.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        _logoutButton.CustomMinimumSize = new Vector2(270, 78);
        _logoutButton.Pressed += LogoutPressed;
        accountRow.AddChild(_logoutButton);
        _sessionSection.AddChild(accountRow);

        var cloudRow = new HBoxContainer();
        cloudRow.AddThemeConstantOverride("separation", 14);
        _downloadButton = MakeButton("Steam 저장 → iPhone으로 받기", new Color("2f73a9"));
        _downloadButton.Pressed += DownloadPressed;
        cloudRow.AddChild(_downloadButton);
        _uploadButton = MakeButton("iPhone 저장 → Steam에 업로드", new Color("9b6630"));
        _uploadButton.Pressed += UploadPressed;
        cloudRow.AddChild(_uploadButton);
        _sessionSection.AddChild(cloudRow);
        content.AddChild(_sessionSection);

        content.AddChild(new HSeparator());

        _logView = new RichTextLabel
        {
            BbcodeEnabled = false,
            FitContent = false,
            CustomMinimumSize = new Vector2(0, 130),
            ScrollActive = true,
        };
        _logView.AddThemeFontSizeOverride("normal_font_size", 21);
        content.AddChild(_logView);

        _startButton = MakeButton("게임 시작", new Color("3b8a50"), height: 82, fontSize: 32);
        _startButton.Pressed += StartGamePressed;
        content.AddChild(_startButton);
        content.AddChild(MakeLabel(
            "Steam 로그인이나 네트워크 연결 없이도 게임 시작은 가능합니다.",
            21,
            new Color("9eabc0"),
            centered: true
        ));
    }

    private void UpdateResponsiveLayout()
    {
        var viewportSize = GetViewportRect().Size;
        if (viewportSize.X <= 0 || viewportSize.Y <= 0)
            return;

        var left = SafeAreaPadding;
        var right = SafeAreaPadding;
        var top = SafeAreaPadding;
        var bottom = SafeAreaPadding;
        var windowSize = DisplayServer.WindowGetSize();
        var safeArea = DisplayServer.GetDisplaySafeArea();
        if (
            windowSize.X > 0
            && windowSize.Y > 0
            && safeArea.Size.X > 0
            && safeArea.Size.Y > 0
        )
        {
            var windowPosition = DisplayServer.WindowGetPosition();
            var windowEnd = windowPosition + windowSize;
            var safeEnd = safeArea.Position + safeArea.Size;

            // DisplayServer reports physical display pixels while Control layout can
            // use a scaled viewport. Convert the four insets into viewport units.
            var scaleX = viewportSize.X / windowSize.X;
            var scaleY = viewportSize.Y / windowSize.Y;
            left += Mathf.RoundToInt(Mathf.Max(0, safeArea.Position.X - windowPosition.X) * scaleX);
            right += Mathf.RoundToInt(Mathf.Max(0, windowEnd.X - safeEnd.X) * scaleX);
            top += Mathf.RoundToInt(Mathf.Max(0, safeArea.Position.Y - windowPosition.Y) * scaleY);
            bottom += Mathf.RoundToInt(Mathf.Max(0, windowEnd.Y - safeEnd.Y) * scaleY);
        }

        // A malformed desktop fallback must not be allowed to collapse the panel.
        left = Math.Min(left, Mathf.RoundToInt(viewportSize.X * 0.25f));
        right = Math.Min(right, Mathf.RoundToInt(viewportSize.X * 0.25f));
        top = Math.Min(top, Mathf.RoundToInt(viewportSize.Y * 0.25f));
        bottom = Math.Min(bottom, Mathf.RoundToInt(viewportSize.Y * 0.25f));

        _outerMargin.AddThemeConstantOverride("margin_left", left);
        _outerMargin.AddThemeConstantOverride("margin_right", right);
        _outerMargin.AddThemeConstantOverride("margin_top", top);
        _outerMargin.AddThemeConstantOverride("margin_bottom", bottom);

        // Use the available phone width without turning landscape controls into
        // excessively long rows. Height stays content-driven, and the surrounding
        // ScrollContainer keeps every control reachable when the keyboard is open.
        var availableWidth = Mathf.Max(0, viewportSize.X - left - right);
        _panel.CustomMinimumSize = new Vector2(Mathf.Min(availableWidth, MaxPanelWidth), 0);
    }

    private async void LoginPressed()
    {
        if (_loginCancellation is not null)
        {
            CancelLogin("Steam 로그인을 취소하는 중입니다…");
            return;
        }
        if (_busy)
            return;
        var username = _username.Text.Trim();
        var password = _password.Text;
        if (username.Length == 0 || password.Length == 0)
        {
            SetStatus("Steam 계정 이름과 비밀번호를 입력해 주세요.", error: true);
            return;
        }

        var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _loginCancellation = cancellation;
        _loginCancelRequested = false;
        _loginStartedAt = System.Environment.TickCount64;
        _lastElapsedSeconds = -1;
        _lastLoginProgress = "Steam 로그인 시작: 서버에 연결하는 중입니다…";
        SetLoginInProgress(true);
        SetStatus(_lastLoginProgress);
        AppendLog("Steam 로그인 요청을 시작했습니다.");
        WriteDiagnostic("Steam 로그인 요청을 시작했습니다.");
        _password.Text = string.Empty;
        _activeAuth = new SteamAuth
        {
            Log = PostProgress,
            DiagnosticLog = WriteDiagnostic,
        };
        _activeAuth.CodeProvider = async previousIncorrect =>
        {
            _guardCodeCompletion = new TaskCompletionSource<string>(
                TaskCreationOptions.RunContinuationsAsynchronously
            );
            PostToMain(() =>
            {
                _guardCode.Editable = true;
                _guardButton.Disabled = false;
                _guardCode.Text = string.Empty;
                _guardCode.GrabFocus();
                SetStatus(
                    previousIncorrect
                        ? "코드가 올바르지 않습니다. 새 Steam Guard 코드를 입력해 주세요."
                        : "Steam이 Guard 코드를 요청했습니다. Steam 앱의 Guard 탭에서 코드를 확인해 입력해 주세요."
                );
            });
            return await _guardCodeCompletion.Task
                .WaitAsync(cancellation.Token)
                .ConfigureAwait(false);
        };

        try
        {
            var authResult = await _activeAuth.LoginAsync(
                username,
                password,
                _credentials?.GuardData,
                cancellation.Token
            ).ConfigureAwait(false);
            var newCredentials = new SteamCredentials(
                authResult.AccountName,
                authResult.RefreshToken,
                authResult.GuardData
            );

            using (var cloud = new SteamCloudClient(newCredentials) { Log = PostProgress })
            {
                PostProgress("Slay the Spire 2 소유권을 확인하는 중입니다…");
                if (!await cloud.VerifyOwnershipAsync(cancellation.Token).ConfigureAwait(false))
                    throw new InvalidOperationException(
                        "이 Steam 계정에서 Slay the Spire 2 소유권을 확인할 수 없습니다."
                    );
            }

            SteamCredentialStore.Save(newCredentials);
            PostToMain(() =>
            {
                _credentials = newCredentials;
                UpdateSessionView();
                SetStatus("성공: Steam 로그인과 게임 소유권 확인이 완료되었습니다.", success: true);
                AppendLog("갱신 토큰을 iOS Keychain에 저장했습니다. 비밀번호는 저장하지 않았습니다.");
            });
        }
        catch (OperationCanceledException)
        {
            var message = _loginCancelRequested
                ? "Steam 로그인을 취소했습니다. 다시 시도하거나 게임을 바로 시작할 수 있습니다."
                : "Steam 로그인 시간이 2분을 초과했습니다. 네트워크와 Steam Guard 승인을 확인한 뒤 다시 시도해 주세요.";
            PostToMain(() => SetStatus(message, error: !_loginCancelRequested));
        }
        catch (Exception exception)
        {
            WriteDiagnostic($"Steam 로그인 실패: {exception}");
            PostToMain(() => SetStatus($"Steam 로그인 실패: {exception.Message}", error: true));
        }
        finally
        {
            _activeAuth?.Dispose();
            _activeAuth = null;
            PostToMain(() =>
            {
                if (ReferenceEquals(_loginCancellation, cancellation))
                {
                    _loginCancellation = null;
                    _guardCodeCompletion = null;
                    _guardCode.Text = string.Empty;
                    _guardCode.Editable = false;
                    _guardButton.Disabled = true;
                    SetLoginInProgress(false);
                    cancellation.Dispose();
                }
            });
        }
    }

    private void CancelLogin(string status)
    {
        _loginCancelRequested = true;
        SetStatus(status);
        _guardCodeCompletion?.TrySetCanceled();
        _loginCancellation?.Cancel();
    }

    private void SubmitGuardCode()
    {
        var code = _guardCode.Text.Trim();
        if (code.Length == 0)
            return;
        SetStatus("Steam Guard 코드를 확인하는 중입니다…");
        _guardCodeCompletion?.TrySetResult(code);
    }

    private void DownloadPressed()
    {
        if (!ArmOrConfirm(CloudAction.Download))
            return;
        SetBusy(true);
        _ = RunCloudOperationAsync(download: true);
    }

    private void UploadPressed()
    {
        if (!ArmOrConfirm(CloudAction.Upload))
            return;
        SetBusy(true);
        _ = RunCloudOperationAsync(download: false);
    }

    private bool ArmOrConfirm(CloudAction action)
    {
        if (_busy || _credentials is null)
            return false;
        if (_armedAction != action || System.Environment.TickCount64 > _armedUntil)
        {
            _armedAction = action;
            _armedUntil = System.Environment.TickCount64 + 15_000;
            if (action == CloudAction.Download)
            {
                _downloadButton.Text = "확인: Steam 저장으로 iPhone 덮어쓰기";
                SetStatus("기존 iPhone 저장을 백업한 뒤 Steam 저장으로 교체합니다. 15초 안에 다시 눌러 확인하세요.");
            }
            else
            {
                _uploadButton.Text = "확인: iPhone 저장을 Steam에 업로드";
                SetStatus("덮어쓸 Steam 파일을 iPhone에 백업한 뒤 업로드합니다. 15초 안에 다시 눌러 확인하세요.");
            }
            return false;
        }

        DisarmCloudAction();
        return true;
    }

    private async Task RunCloudOperationAsync(bool download)
    {
        var credentials = _credentials;
        if (credentials is null)
            return;
        try
        {
            using var cloud = new SteamCloudClient(credentials) { Log = PostProgress };
            var saveRoot = ProjectSettings.GlobalizePath("user://default/1");
            var backupRoot = ProjectSettings.GlobalizePath("user://sts2-apple-backups");
            var synchronizer = new SteamSaveSynchronizer(cloud, saveRoot, backupRoot)
            {
                Progress = PostProgress,
            };

            var result = download
                ? await synchronizer.DownloadToIphoneAsync().ConfigureAwait(false)
                : await synchronizer.UploadFromIphoneAsync().ConfigureAwait(false);
            PostToMain(() =>
            {
                var direction = download ? "iPhone에 받은" : "Steam에 올린";
                var backup = result.BackupDirectory is null
                    ? "교체된 기존 파일 없음"
                    : $"백업 {result.BackupCount}개: user://sts2-apple-backups";
                SetStatus($"완료: {direction} 파일 {result.FileCount}개 · {backup}");
            });
        }
        catch (Exception exception)
        {
            PostToMain(() =>
            {
                SetStatus($"Steam Cloud 작업 실패: {exception.Message}", error: true);
                AppendLog("인증 만료 오류라면 Steam 로그아웃 후 다시 로그인해 주세요.");
            });
        }
        finally
        {
            PostToMain(() => SetBusy(false));
        }
    }

    private void LogoutPressed()
    {
        if (_busy)
            return;
        try
        {
            SteamCredentialStore.Clear();
            _credentials = null;
            UpdateSessionView();
            SetStatus("이 iPhone의 Steam 세션을 Keychain에서 삭제했습니다.");
        }
        catch (Exception exception)
        {
            SetStatus($"Steam 로그아웃 실패: {exception.Message}", error: true);
        }
    }

    private void StartGamePressed()
    {
        if (_busy || _gameStarting)
            return;
        if (_loginCancellation is not null)
            CancelLogin("Steam 로그인은 취소하고 게임을 시작합니다…");
        _ = StartGameAsync();
    }

    private async Task StartGameAsync()
    {
        _gameStarting = true;
        SetBusy(true);
        SetStatus("게임을 시작하는 중입니다…");
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

        Visible = false;
        MouseFilter = MouseFilterEnum.Ignore;
        try
        {
            var game = NGame.Instance
                ?? throw new InvalidOperationException("게임 루트가 준비되지 않았습니다.");
            await game.Sts2AppleStartGame();
            QueueFree();
        }
        catch (Exception exception)
        {
            Visible = true;
            MouseFilter = MouseFilterEnum.Stop;
            _gameStarting = false;
            SetBusy(false);
            SetStatus($"게임 시작 실패: {exception.Message}", error: true);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _loginButton.Disabled = busy;
        _downloadButton.Disabled = busy;
        _uploadButton.Disabled = busy;
        _logoutButton.Disabled = busy;
        _startButton.Disabled = busy && !_gameStarting;
    }

    private void SetLoginInProgress(bool inProgress)
    {
        _username.Editable = !inProgress;
        _password.Editable = !inProgress;
        _loginButton.Disabled = false;
        _loginButton.Text = inProgress ? "로그인 중… / 취소" : "Steam 로그인";
        _startButton.Disabled = false;
    }

    private void UpdateSessionView()
    {
        var loggedIn = _credentials is not null;
        _loginSection.Visible = !loggedIn;
        _sessionSection.Visible = loggedIn;
        _accountLabel.Text = loggedIn
            ? $"Steam 계정: {_credentials!.AccountName}"
            : string.Empty;
        DisarmCloudAction();
    }

    private void DisarmCloudAction()
    {
        _armedAction = CloudAction.None;
        _armedUntil = 0;
        if (_downloadButton is not null)
            _downloadButton.Text = "Steam 저장 → iPhone으로 받기";
        if (_uploadButton is not null)
            _uploadButton.Text = "iPhone 저장 → Steam에 업로드";
    }

    private void PostProgress(string message)
    {
        _lastLoginProgress = message;
        WriteDiagnostic(message);
        PostToMain(() =>
        {
            SetStatus(message);
            AppendLog(message);
        });
    }

    private void WriteDiagnostic(string message)
    {
        if (_diagnosticLogPath.Length == 0)
            return;

        try
        {
            lock (_diagnosticLogLock)
                File.AppendAllText(
                    _diagnosticLogPath,
                    $"{DateTimeOffset.Now:O} [thread {System.Environment.CurrentManagedThreadId}] {message}{System.Environment.NewLine}"
                );
        }
        catch
        {
            // Diagnostics must never interfere with login.
        }
    }

    private void PostToMain(Action action) => _mainThreadActions.Enqueue(action);

    private void SetStatus(string message, bool error = false, bool success = false)
    {
        _statusLabel.Text = message;
        _statusLabel.Modulate = error
            ? new Color("ff8b8b")
            : success
                ? new Color("7fd69b")
                : new Color("e8d8b9");
    }

    private void AppendLog(string message)
    {
        _logLines.Enqueue($"{DateTime.Now:HH:mm:ss}  {message}");
        while (_logLines.Count > 10)
            _logLines.Dequeue();
        _logView.Text = string.Join('\n', _logLines);
        _logView.ScrollToLine(_logLines.Count);
    }

    private static Label MakeLabel(string text, int size, Color color, bool centered = false)
    {
        var label = new Label
        {
            Text = text,
            Modulate = color,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = centered ? HorizontalAlignment.Center : HorizontalAlignment.Left,
        };
        label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    private static LineEdit MakeInput(string placeholder, bool secret = false)
    {
        var input = new LineEdit
        {
            PlaceholderText = placeholder,
            Secret = secret,
            CustomMinimumSize = new Vector2(0, 78),
        };
        input.AddThemeFontSizeOverride("font_size", 28);
        return input;
    }

    private static Button MakeButton(
        string text,
        Color color,
        float height = 78,
        int fontSize = 28
    )
    {
        var button = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(0, height),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        button.AddThemeFontSizeOverride("font_size", fontSize);
        var normal = new StyleBoxFlat
        {
            BgColor = color,
            CornerRadiusTopLeft = 14,
            CornerRadiusTopRight = 14,
            CornerRadiusBottomLeft = 14,
            CornerRadiusBottomRight = 14,
            ContentMarginLeft = 22,
            ContentMarginRight = 22,
        };
        button.AddThemeStyleboxOverride("normal", normal);
        var hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = color.Lightened(0.12f);
        button.AddThemeStyleboxOverride("hover", hover);
        var pressed = (StyleBoxFlat)normal.Duplicate();
        pressed.BgColor = color.Darkened(0.12f);
        button.AddThemeStyleboxOverride("pressed", pressed);
        return button;
    }

    private static StyleBoxFlat MakePanelStyle() => new()
    {
        BgColor = new Color("202937e8"),
        BorderColor = new Color("4d5b70"),
        BorderWidthLeft = 2,
        BorderWidthTop = 2,
        BorderWidthRight = 2,
        BorderWidthBottom = 2,
        CornerRadiusTopLeft = 22,
        CornerRadiusTopRight = 22,
        CornerRadiusBottomLeft = 22,
        CornerRadiusBottomRight = 22,
    };
}
