using FaceGuard.Models;
using FaceGuard.Services;
using FaceGuard.Vision;
using Microsoft.Win32;
using OpenCvSharp;
using OpenCvSharp.Extensions;

namespace FaceGuard.UI;

public sealed class MainForm : Form
{
    private const int EnrollmentSampleTarget = 5;

    private readonly SettingsStore _settingsStore;
    private readonly PresenceMonitorService _monitor;
    private readonly object _settingsLock = new();
    private AppSettings _settings;

    private YuNetDetector? _detector;
    private SFaceRecognizer? _recognizer;

    private readonly CancellationTokenSource _workerCts = new();
    private Task? _cameraTask;
    private volatile bool _isEnrolling;
    private volatile int _activeCameraIndex;
    private volatile bool _cameraRestartRequested;
    private readonly List<float[]> _pendingEnrollmentSamples = [];
    private DateTimeOffset _lastEnrollmentCaptureUtc = DateTimeOffset.MinValue;

    private bool _allowExit;
    private bool _trayHintShown;

    private readonly PictureBox _previewBox;
    private readonly Label _switchStatusLabel;
    private readonly ToggleSwitch _enableSwitch;
    private readonly Label _stateBadge;
    private readonly Label _countdownLabel;
    private readonly ProgressBar _countdownBar;
    private readonly Label _faceInfoLabel;
    private readonly Label _enrollmentStatusLabel;
    private readonly Label _pinStatusLabel;

    private readonly Button _enrollButton;
    private readonly Button _clearProfileButton;
    private readonly Button _toggleEnableButton;
    private readonly Button _lockNowButton;
    private readonly Button _setPinButton;
    private readonly Button _removePinButton;

    private readonly NumericUpDown _timeoutInput;
    private readonly TrackBar _thresholdTrack;
    private readonly Label _thresholdValueLabel;
    private readonly NumericUpDown _cameraIndexInput;
    private readonly CheckBox _startMonitoringCheck;
    private readonly CheckBox _startMinimizedCheck;
    private readonly CheckBox _startWithWindowsCheck;

    private readonly CheckBox _blackoutCheck;
    private readonly CheckBox _displayOffCheck;
    private readonly NumericUpDown _maxBlackoutInput;
    private readonly CheckBox _telegramCheck;
    private readonly TextBox _telegramTokenBox;
    private readonly TextBox _telegramChatIdBox;
    private readonly Button _detectChatIdButton;
    private readonly Button _sendTestButton;
    private readonly Label _telegramStatusLabel;

    private readonly BlackoutOverlay _overlay = new();
    private readonly System.Windows.Forms.Timer _blackoutTimer;
    private const uint BlackoutInputIgnoreMs = 2000;
    private static readonly TimeSpan IntruderAlertCooldown = TimeSpan.FromSeconds(60);
    private DateTimeOffset _lastIntruderAlertUtc = DateTimeOffset.MinValue;

    private readonly NotifyIcon _trayIcon;
    private readonly ToolStripMenuItem _trayPauseMenuItem;

    private readonly Icon _greenIcon;
    private readonly Icon _amberIcon;
    private readonly Icon _grayIcon;

    public MainForm(bool startMinimized)
    {
        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();
        _activeCameraIndex = _settings.CameraIndex;

        _monitor = new PresenceMonitorService(
            new WindowsSystemLock(),
            TimeProvider.System,
            _settings.AbsenceTimeoutSeconds,
            _settings.HasEnrolledProfile);
        _monitor.ConfigureBlackout(_settings.BlackoutModeEnabled, _settings.MaxBlackoutMinutes);

        _greenIcon = TrayIconFactory.CreateAppIcon(Color.FromArgb(34, 197, 94));
        _amberIcon = TrayIconFactory.CreateAppIcon(Color.FromArgb(245, 158, 11));
        _grayIcon = TrayIconFactory.CreateAppIcon(Color.FromArgb(148, 163, 184));

        Text = "FaceGuard — Auto-Lock & Windows Hello Companion";
        Icon = _greenIcon;
        MinimumSize = new System.Drawing.Size(980, 650);
        ClientSize = new System.Drawing.Size(1020, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 24, 39);
        ForeColor = Color.FromArgb(243, 244, 246);
        Font = new Font("Segoe UI", 9.5f);

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Padding = new Padding(16)
        };
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));
        rootLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));

        // Left: Camera preview card
        var previewCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(31, 41, 55),
            Padding = new Padding(12),
            Margin = new Padding(0, 0, 12, 0)
        };

        var previewHeader = new Label
        {
            Text = "Live Camera Monitor",
            Dock = DockStyle.Top,
            Height = 28,
            Font = new Font("Segoe UI Semibold", 11f),
            ForeColor = Color.White
        };

        _previewBox = new PictureBox
        {
            Dock = DockStyle.Fill,
            SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.FromArgb(10, 14, 22)
        };

        _faceInfoLabel = new Label
        {
            Text = "Initializing models & camera...",
            Dock = DockStyle.Bottom,
            Height = 28,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(156, 163, 175)
        };

        previewCard.Controls.Add(_previewBox);
        previewCard.Controls.Add(_faceInfoLabel);
        previewCard.Controls.Add(previewHeader);

        // Right: Controls & status panel
        var sidePanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Color.Transparent
        };

        // Status Card
        var statusCard = CreateCard(390, 166);
        var switchCaption = new Label
        {
            Text = "Auto-Lock Protection",
            Location = new System.Drawing.Point(14, 14),
            Size = new System.Drawing.Size(185, 24),
            Font = new Font("Segoe UI Semibold", 10f),
            ForeColor = Color.White
        };

        _switchStatusLabel = new Label
        {
            Text = "ON",
            Location = new System.Drawing.Point(248, 14),
            Size = new System.Drawing.Size(64, 24),
            Font = new Font("Segoe UI Bold", 9.5f),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(34, 197, 94)
        };

        _enableSwitch = new ToggleSwitch
        {
            Location = new System.Drawing.Point(318, 12),
            Size = new System.Drawing.Size(56, 28),
            Checked = _settings.StartMonitoringOnLaunch && _settings.HasEnrolledProfile
        };
        _enableSwitch.CheckedChanged += OnEnableSwitchChanged;

        _stateBadge = new Label
        {
            Text = "INITIALIZING",
            Location = new System.Drawing.Point(14, 50),
            Size = new System.Drawing.Size(220, 26),
            Font = new Font("Segoe UI Bold", 10.5f),
            ForeColor = Color.FromArgb(96, 165, 250)
        };

        _countdownLabel = new Label
        {
            Text = $"{_settings.AbsenceTimeoutSeconds:0.0}s",
            Location = new System.Drawing.Point(240, 44),
            Size = new System.Drawing.Size(134, 34),
            Font = new Font("Segoe UI Bold", 16f),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.White
        };

        _countdownBar = new ProgressBar
        {
            Location = new System.Drawing.Point(14, 86),
            Size = new System.Drawing.Size(360, 14),
            Maximum = 1000,
            Value = 1000
        };

        _toggleEnableButton = CreateActionButton("Disable", Color.FromArgb(55, 65, 81), 14, 114, 174);
        _toggleEnableButton.Click += OnToggleEnableClick;

        _lockNowButton = CreateActionButton("Lock Windows Now", Color.FromArgb(220, 38, 38), 200, 114, 174);
        _lockNowButton.Click += OnLockNowClick;

        statusCard.Controls.AddRange([
            switchCaption, _switchStatusLabel, _enableSwitch,
            _stateBadge, _countdownLabel, _countdownBar,
            _toggleEnableButton, _lockNowButton
        ]);

        // Enrollment & PIN Card
        var profileCard = CreateCard(390, 176);
        var profileTitle = new Label
        {
            Text = "Face Profile & Fallback PIN",
            Location = new System.Drawing.Point(14, 12),
            Size = new System.Drawing.Size(360, 24),
            Font = new Font("Segoe UI Semibold", 10.5f),
            ForeColor = Color.White
        };

        _enrollmentStatusLabel = new Label
        {
            Location = new System.Drawing.Point(14, 38),
            Size = new System.Drawing.Size(360, 22),
            ForeColor = Color.FromArgb(209, 213, 219)
        };

        _enrollButton = CreateActionButton("Enroll Face (5 Samples)", Color.FromArgb(37, 99, 235), 14, 66, 210);
        _enrollButton.Click += OnEnrollClick;

        _clearProfileButton = CreateActionButton("Clear Profile", Color.FromArgb(75, 85, 99), 234, 66, 140);
        _clearProfileButton.Click += OnClearProfileClick;

        _pinStatusLabel = new Label
        {
            Location = new System.Drawing.Point(14, 108),
            Size = new System.Drawing.Size(360, 20),
            ForeColor = Color.FromArgb(156, 163, 175)
        };

        _setPinButton = CreateActionButton("Set / Change PIN", Color.FromArgb(55, 65, 81), 14, 132, 174);
        _setPinButton.Click += OnSetPinClick;

        _removePinButton = CreateActionButton("Remove PIN", Color.FromArgb(55, 65, 81), 200, 132, 174);
        _removePinButton.Click += OnRemovePinClick;

        profileCard.Controls.AddRange([
            profileTitle, _enrollmentStatusLabel, _enrollButton, _clearProfileButton,
            _pinStatusLabel, _setPinButton, _removePinButton
        ]);

        // Settings Card
        var settingsCard = CreateCard(390, 216);
        var settingsTitle = new Label
        {
            Text = "Lock & Recognition Settings",
            Location = new System.Drawing.Point(14, 12),
            Size = new System.Drawing.Size(360, 24),
            Font = new Font("Segoe UI Semibold", 10.5f),
            ForeColor = Color.White
        };

        var timeoutCaption = new Label
        {
            Text = "Blackout / lock after absence (sec):",
            Location = new System.Drawing.Point(14, 46),
            Size = new System.Drawing.Size(260, 24),
            ForeColor = Color.Gainsboro
        };

        _timeoutInput = new NumericUpDown
        {
            Location = new System.Drawing.Point(280, 42),
            Size = new System.Drawing.Size(94, 28),
            Minimum = 5,
            Maximum = 300,
            Value = _settings.AbsenceTimeoutSeconds,
            BackColor = Color.FromArgb(55, 65, 81),
            ForeColor = Color.White
        };
        _timeoutInput.ValueChanged += OnSettingsChanged;

        var thresholdCaption = new Label
        {
            Text = "Match strictness:",
            Location = new System.Drawing.Point(14, 80),
            Size = new System.Drawing.Size(130, 24),
            ForeColor = Color.Gainsboro
        };

        _thresholdValueLabel = new Label
        {
            Text = $"{_settings.RecognitionThreshold:0.00}",
            Location = new System.Drawing.Point(324, 80),
            Size = new System.Drawing.Size(50, 24),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Color.FromArgb(96, 165, 250)
        };

        _thresholdTrack = new TrackBar
        {
            Location = new System.Drawing.Point(145, 74),
            Size = new System.Drawing.Size(176, 36),
            Minimum = 30,
            Maximum = 65,
            TickFrequency = 5,
            Value = Math.Clamp((int)MathF.Round(_settings.RecognitionThreshold * 100f), 30, 65)
        };
        _thresholdTrack.Scroll += OnSettingsChanged;

        var cameraCaption = new Label
        {
            Text = "Webcam device index:",
            Location = new System.Drawing.Point(14, 114),
            Size = new System.Drawing.Size(185, 24),
            ForeColor = Color.Gainsboro
        };

        _cameraIndexInput = new NumericUpDown
        {
            Location = new System.Drawing.Point(280, 110),
            Size = new System.Drawing.Size(94, 28),
            Minimum = 0,
            Maximum = 8,
            Value = _settings.CameraIndex,
            BackColor = Color.FromArgb(55, 65, 81),
            ForeColor = Color.White
        };
        _cameraIndexInput.ValueChanged += OnCameraIndexChanged;

        _startMonitoringCheck = new CheckBox
        {
            Text = "Start monitoring on launch",
            Location = new System.Drawing.Point(14, 144),
            Size = new System.Drawing.Size(220, 22),
            Checked = _settings.StartMonitoringOnLaunch,
            ForeColor = Color.Gainsboro
        };
        _startMonitoringCheck.CheckedChanged += OnSettingsChanged;

        _startMinimizedCheck = new CheckBox
        {
            Text = "Start minimized",
            Location = new System.Drawing.Point(240, 144),
            Size = new System.Drawing.Size(134, 22),
            Checked = _settings.StartMinimizedToTray,
            ForeColor = Color.Gainsboro
        };
        _startMinimizedCheck.CheckedChanged += OnSettingsChanged;

        _startWithWindowsCheck = new CheckBox
        {
            Text = "Start automatically with Windows",
            Location = new System.Drawing.Point(14, 174),
            Size = new System.Drawing.Size(350, 22),
            Checked = _settings.StartWithWindows || StartupManager.IsEnabled(),
            ForeColor = Color.Gainsboro
        };
        _startWithWindowsCheck.CheckedChanged += OnStartupCheckChanged;

        settingsCard.Controls.AddRange([
            settingsTitle, timeoutCaption, _timeoutInput,
            thresholdCaption, _thresholdTrack, _thresholdValueLabel,
            cameraCaption, _cameraIndexInput,
            _startMonitoringCheck, _startMinimizedCheck, _startWithWindowsCheck
        ]);

        // Blackout & Intruder Alerts Card
        var alertsCard = CreateCard(390, 334);
        var alertsTitle = new Label
        {
            Text = "Blackout & Intruder Alerts",
            Location = new System.Drawing.Point(14, 12),
            Size = new System.Drawing.Size(360, 24),
            Font = new Font("Segoe UI Semibold", 10.5f),
            ForeColor = Color.White
        };

        _blackoutCheck = new CheckBox
        {
            Text = "Black out screen instead of locking (keeps watching)",
            Location = new System.Drawing.Point(14, 42),
            Size = new System.Drawing.Size(360, 22),
            Checked = _settings.BlackoutModeEnabled,
            ForeColor = Color.Gainsboro
        };
        _blackoutCheck.CheckedChanged += OnAlertSettingsChanged;

        _displayOffCheck = new CheckBox
        {
            Text = "Turn the display off during blackout",
            Location = new System.Drawing.Point(14, 68),
            Size = new System.Drawing.Size(360, 22),
            Checked = _settings.BlackoutTurnsDisplayOff,
            ForeColor = Color.Gainsboro
        };
        _displayOffCheck.CheckedChanged += OnAlertSettingsChanged;

        var maxBlackoutCaption = new Label
        {
            Text = "Real Windows lock after blackout (min):",
            Location = new System.Drawing.Point(14, 100),
            Size = new System.Drawing.Size(260, 24),
            ForeColor = Color.Gainsboro
        };

        _maxBlackoutInput = new NumericUpDown
        {
            Location = new System.Drawing.Point(280, 96),
            Size = new System.Drawing.Size(94, 28),
            Minimum = 1,
            Maximum = 120,
            Value = _settings.MaxBlackoutMinutes,
            BackColor = Color.FromArgb(55, 65, 81),
            ForeColor = Color.White
        };
        _maxBlackoutInput.ValueChanged += OnAlertSettingsChanged;

        _telegramCheck = new CheckBox
        {
            Text = "Send intruder photo to Telegram",
            Location = new System.Drawing.Point(14, 134),
            Size = new System.Drawing.Size(360, 22),
            Checked = _settings.TelegramAlertsEnabled,
            ForeColor = Color.Gainsboro
        };
        _telegramCheck.CheckedChanged += OnAlertSettingsChanged;

        var tokenCaption = new Label
        {
            Text = "Bot token:",
            Location = new System.Drawing.Point(14, 168),
            Size = new System.Drawing.Size(90, 24),
            ForeColor = Color.Gainsboro
        };

        _telegramTokenBox = new TextBox
        {
            Location = new System.Drawing.Point(110, 164),
            Size = new System.Drawing.Size(264, 28),
            UseSystemPasswordChar = true,
            Text = SecretProtector.Unprotect(_settings.TelegramBotTokenProtected) ?? "",
            BackColor = Color.FromArgb(55, 65, 81),
            ForeColor = Color.White
        };
        _telegramTokenBox.TextChanged += OnAlertSettingsChanged;

        var chatIdCaption = new Label
        {
            Text = "Chat ID:",
            Location = new System.Drawing.Point(14, 202),
            Size = new System.Drawing.Size(90, 24),
            ForeColor = Color.Gainsboro
        };

        _telegramChatIdBox = new TextBox
        {
            Location = new System.Drawing.Point(110, 198),
            Size = new System.Drawing.Size(264, 28),
            Text = _settings.TelegramChatId ?? "",
            BackColor = Color.FromArgb(55, 65, 81),
            ForeColor = Color.White
        };
        _telegramChatIdBox.TextChanged += OnAlertSettingsChanged;

        _detectChatIdButton = CreateActionButton("Detect Chat ID", Color.FromArgb(55, 65, 81), 14, 236, 174);
        _detectChatIdButton.Click += OnDetectChatIdClick;

        _sendTestButton = CreateActionButton("Send Test Message", Color.FromArgb(37, 99, 235), 200, 236, 174);
        _sendTestButton.Click += OnSendTestClick;

        _telegramStatusLabel = new Label
        {
            Text = "Create a bot with @BotFather, paste its token, send your bot any message, then click Detect Chat ID.",
            Location = new System.Drawing.Point(14, 278),
            Size = new System.Drawing.Size(360, 48),
            ForeColor = Color.FromArgb(156, 163, 175)
        };

        alertsCard.Controls.AddRange([
            alertsTitle, _blackoutCheck, _displayOffCheck, maxBlackoutCaption, _maxBlackoutInput,
            _telegramCheck, tokenCaption, _telegramTokenBox, chatIdCaption, _telegramChatIdBox,
            _detectChatIdButton, _sendTestButton, _telegramStatusLabel
        ]);

        // Windows Hello Info Card
        var infoLabel = new Label
        {
            Text = "How it works: when your face is absent for the timeout, the screen blacks out while the camera keeps watching. When you come back, the screen turns on instantly. If someone else appears (their photo goes to Telegram), someone uses the keyboard/mouse, or the blackout runs too long, Windows is locked for real and Windows Hello / your PIN unlocks it.",
            Size = new System.Drawing.Size(390, 96),
            Padding = new Padding(4),
            ForeColor = Color.FromArgb(156, 163, 175)
        };

        sidePanel.Controls.AddRange([statusCard, profileCard, settingsCard, alertsCard, infoLabel]);

        rootLayout.Controls.Add(previewCard, 0, 0);
        rootLayout.Controls.Add(sidePanel, 1, 0);
        Controls.Add(rootLayout);

        // System tray
        _trayPauseMenuItem = new ToolStripMenuItem("Disable FaceGuard", null, OnToggleEnableClick);
        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add("Open FaceGuard", null, (_, _) => RestoreFromTray());
        trayMenu.Items.Add(_trayPauseMenuItem);
        trayMenu.Items.Add("Lock Windows Now", null, OnLockNowClick);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add("Exit", null, OnExitMenuClick);

        _trayIcon = new NotifyIcon
        {
            Icon = _greenIcon,
            Text = "FaceGuard",
            Visible = true,
            ContextMenuStrip = trayMenu
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        _monitor.StatusChanged += OnMonitorStatusChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;

        _blackoutTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _blackoutTimer.Tick += OnBlackoutTimerTick;
        _blackoutTimer.Start();

        RefreshProfileAndPinLabels();
        _displayOffCheck.Enabled = _settings.BlackoutModeEnabled;
        _maxBlackoutInput.Enabled = _settings.BlackoutModeEnabled;

        if (startMinimized || _settings.StartMinimizedToTray)
        {
            WindowState = FormWindowState.Minimized;
            ShowInTaskbar = false;
        }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        if (WindowState == FormWindowState.Minimized && !ShowInTaskbar)
        {
            Hide();
        }

        if (!InitializeModels())
        {
            return;
        }

        if (_settings.StartMonitoringOnLaunch)
        {
            _monitor.StartMonitoring();
        }
        else
        {
            _monitor.SetEnabled(false);
        }

        _cameraTask = Task.Run(() => CameraLoop(_workerCts.Token));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            ShowInTaskbar = false;
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _trayIcon.ShowBalloonTip(2500, "FaceGuard Running in Tray", "FaceGuard keeps protecting your PC in the background. Right-click the tray icon to Exit.", ToolTipIcon.Info);
            }
            return;
        }

        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _monitor.StatusChanged -= OnMonitorStatusChanged;

        _blackoutTimer.Stop();
        _blackoutTimer.Dispose();
        _overlay.Dispose();

        _workerCts.Cancel();
        try
        {
            _cameraTask?.Wait(1500);
        }
        catch
        {
            // Ignore shutdown cancellation errors.
        }

        _detector?.Dispose();
        _recognizer?.Dispose();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _greenIcon.Dispose();
        _amberIcon.Dispose();
        _grayIcon.Dispose();

        base.OnFormClosing(e);
    }

    private bool InitializeModels()
    {
        string modelsDir = Path.Combine(AppContext.BaseDirectory, "models");
        string yunetPath = Path.Combine(modelsDir, "face_detection_yunet_2023mar.onnx");
        string sfacePath = Path.Combine(modelsDir, "face_recognition_sface_2021dec.onnx");

        if (!File.Exists(yunetPath) || !File.Exists(sfacePath))
        {
            _faceInfoLabel.Text = "Missing ONNX models in models/ folder.";
            _stateBadge.Text = "MODEL ERROR";
            _stateBadge.ForeColor = Color.FromArgb(248, 113, 113);
            MessageBox.Show(
                this,
                $"Could not find required ONNX models in:\n{modelsDir}",
                "FaceGuard Initialization Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return false;
        }

        _detector = new YuNetDetector(yunetPath);
        _recognizer = new SFaceRecognizer(sfacePath);
        return true;
    }

    private void CameraLoop(CancellationToken token)
    {
        VideoCapture? capture = null;

        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!_monitor.ShouldCaptureCamera)
                {
                    ReleaseCapture(ref capture);
                    UpdatePreviewStatus(_monitor.State == MonitorState.Paused
                        ? "FaceGuard is disabled (camera off)."
                        : "Camera paused while Windows is locked.");
                    Thread.Sleep(300);
                    continue;
                }

                if (_cameraRestartRequested || capture is null || !capture.IsOpened())
                {
                    _cameraRestartRequested = false;
                    ReleaseCapture(ref capture);
                    capture = OpenCamera(_activeCameraIndex);
                    if (capture is null)
                    {
                        // Can't watch for the owner or intruders without a camera: fall back to a real lock.
                        _monitor.EscalateBlackout("Camera unavailable during blackout");
                        UpdatePreviewStatus($"No webcam available at index {_activeCameraIndex}. Retrying...");
                        Thread.Sleep(1000);
                        continue;
                    }
                }

                using var frame = new Mat();
                if (!capture.Read(frame) || frame.Empty())
                {
                    ReleaseCapture(ref capture);
                    Thread.Sleep(200);
                    continue;
                }

                ProcessFrame(frame);

                int pollMs;
                lock (_settingsLock)
                {
                    pollMs = _settings.PollIntervalMs;
                }
                Thread.Sleep(pollMs);
            }
        }
        finally
        {
            ReleaseCapture(ref capture);
        }
    }

    private void ProcessFrame(Mat frame)
    {
        if (_detector is null || _recognizer is null)
        {
            return;
        }

        float detThreshold;
        float recThreshold;
        List<float[]> enrolledSnapshot;
        lock (_settingsLock)
        {
            detThreshold = _settings.DetectionConfidenceThreshold;
            recThreshold = _settings.RecognitionThreshold;
            enrolledSnapshot = [.. _settings.EnrolledEmbeddings];
        }

        List<FaceDetection> faces = _detector.Detect(frame, detThreshold);
        bool faceDetected = faces.Count > 0;
        bool matchedOwner = false;
        float bestSimilarity = 0f;

        using Mat annotated = frame.Clone();

        if (_isEnrolling)
        {
            HandleEnrollmentFrame(frame, annotated, faces);
            PushPreviewBitmap(annotated, "Enrollment in progress — look straight, then slightly left/right/up/down.");
            return;
        }

        foreach (FaceDetection face in faces)
        {
            float similarity = 0f;
            bool isMatch = false;

            if (enrolledSnapshot.Count > 0)
            {
                float[] embedding = _recognizer.ExtractEmbedding(frame, face);
                similarity = SFaceRecognizer.BestMatchSimilarity(embedding, enrolledSnapshot);
                bestSimilarity = Math.Max(bestSimilarity, similarity);
                isMatch = similarity >= recThreshold;
                if (isMatch)
                {
                    matchedOwner = true;
                }
            }

            Scalar color = enrolledSnapshot.Count == 0
                ? new Scalar(245, 158, 11)
                : isMatch
                    ? new Scalar(34, 197, 94)
                    : new Scalar(68, 68, 239);

            string label = enrolledSnapshot.Count == 0
                ? $"Face ({face.Confidence:0.00}) — Not Enrolled"
                : isMatch
                    ? $"{_settings.EnrolledName} ({similarity:0.00})"
                    : $"Unknown ({similarity:0.00})";

            DrawFaceOverlay(annotated, face, color, label);
        }

        PresenceStatus status = _monitor.EvaluateFrame(faceDetected, matchedOwner, bestSimilarity);
        if (status.IntruderDetected)
        {
            HandleIntruder(frame);
        }

        string info = enrolledSnapshot.Count == 0
            ? "No face profile enrolled yet. Click 'Enroll Face' to start."
            : matchedOwner
                ? $"Verified {_settings.EnrolledName} (similarity {bestSimilarity:0.00} >= {recThreshold:0.00})"
                : faceDetected
                    ? $"Unrecognized face detected (best {bestSimilarity:0.00} < {recThreshold:0.00})"
                    : "No face detected — absence timer counting down";

        PushPreviewBitmap(annotated, info);
    }

    /// <summary>
    /// Saves a photo of the unrecognized person under %LocalAppData%\FaceGuard\Intruders and, if configured,
    /// sends it to Telegram in the background (retrying while offline). Runs on the camera thread.
    /// </summary>
    private void HandleIntruder(Mat frame)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (now - _lastIntruderAlertUtc < IntruderAlertCooldown)
        {
            return;
        }
        _lastIntruderAlertUtc = now;

        Cv2.ImEncode(".jpg", frame, out byte[] jpeg, new ImageEncodingParam(ImwriteFlags.JpegQuality, 90));

        DateTime localTime = DateTime.Now;
        try
        {
            string dir = Path.Combine(Path.GetDirectoryName(SettingsStore.GetDefaultSettingsPath())!, "Intruders");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, $"intruder_{localTime:yyyyMMdd_HHmmss}.jpg"), jpeg);
        }
        catch
        {
            // Saving locally is best-effort; still try to send the alert.
        }

        bool enabled;
        string? token;
        string? chatId;
        lock (_settingsLock)
        {
            enabled = _settings.TelegramAlertsEnabled;
            token = SecretProtector.Unprotect(_settings.TelegramBotTokenProtected);
            chatId = _settings.TelegramChatId;
        }

        if (!enabled || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(chatId))
        {
            return;
        }

        string caption = $"⚠️ FaceGuard: unrecognized person at {Environment.MachineName} on {localTime:yyyy-MM-dd HH:mm:ss}. Windows has been locked.";
        CancellationToken ct = _workerCts.Token;

        _ = Task.Run(async () =>
        {
            TimeSpan[] retryDelays = [TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];
            foreach (TimeSpan delay in retryDelays)
            {
                try
                {
                    await Task.Delay(delay, ct);
                    await TelegramNotifier.SendPhotoAsync(token, chatId, jpeg, caption, ct);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch
                {
                    // Network down or Telegram error: retry with backoff. The photo is also saved locally.
                }
            }
        }, ct);
    }

    private void OnBlackoutTimerTick(object? sender, EventArgs e)
    {
        if (_overlay.IsActive && _overlay.HasInputSinceShown(BlackoutInputIgnoreMs))
        {
            _monitor.NotifyBlackoutInput();
        }
        _monitor.EvaluateTimers();
    }

    private void HandleEnrollmentFrame(Mat rawFrame, Mat annotated, List<FaceDetection> faces)
    {
        if (faces.Count == 1 && _recognizer is not null)
        {
            FaceDetection face = faces[0];
            DrawFaceOverlay(annotated, face, new Scalar(235, 99, 37), $"Capturing {_pendingEnrollmentSamples.Count}/{EnrollmentSampleTarget}");

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if ((now - _lastEnrollmentCaptureUtc).TotalMilliseconds >= 450)
            {
                _lastEnrollmentCaptureUtc = now;
                float[] emb = _recognizer.ExtractEmbedding(rawFrame, face);
                _pendingEnrollmentSamples.Add(emb);

                if (_pendingEnrollmentSamples.Count >= EnrollmentSampleTarget)
                {
                    List<float[]> completed = [.. _pendingEnrollmentSamples];
                    _pendingEnrollmentSamples.Clear();
                    _isEnrolling = false;

                    BeginInvoke(() =>
                    {
                        lock (_settingsLock)
                        {
                            _settings.EnrolledEmbeddings = completed;
                            _settingsStore.Save(_settings);
                        }
                        _monitor.EndEnrollment(hasEnrolledProfile: true, resumeMonitoring: true);
                        RefreshProfileAndPinLabels();
                        _enrollButton.Enabled = true;
                        _enrollButton.Text = "Re-Enroll Face (5 Samples)";
                    });
                }
            }
        }
        else if (faces.Count > 1)
        {
            foreach (FaceDetection f in faces)
            {
                DrawFaceOverlay(annotated, f, new Scalar(68, 68, 239), "Only 1 person during enrollment");
            }
        }
    }

    private static void DrawFaceOverlay(Mat canvas, FaceDetection face, Scalar color, string caption)
    {
        var rect = new Rect(
            (int)face.BoundingBox.X,
            (int)face.BoundingBox.Y,
            Math.Max(1, (int)face.BoundingBox.Width),
            Math.Max(1, (int)face.BoundingBox.Height));
        Cv2.Rectangle(canvas, rect, color, 2);

        foreach (Point2f pt in face.Landmarks)
        {
            Cv2.Circle(canvas, (int)pt.X, (int)pt.Y, 3, color, -1);
        }

        int textY = Math.Max(22, rect.Y - 8);
        Cv2.PutText(canvas, caption, new OpenCvSharp.Point(rect.X, textY), HersheyFonts.HersheySimplex, 0.55, color, 2);
    }

    private static VideoCapture? OpenCamera(int cameraIndex)
    {
        var cap = new VideoCapture(cameraIndex, VideoCaptureAPIs.DSHOW);
        if (!cap.IsOpened())
        {
            cap.Dispose();
            cap = new VideoCapture(cameraIndex, VideoCaptureAPIs.ANY);
        }

        if (!cap.IsOpened())
        {
            cap.Dispose();
            return null;
        }

        cap.Set(VideoCaptureProperties.FrameWidth, 640);
        cap.Set(VideoCaptureProperties.FrameHeight, 480);
        return cap;
    }

    private static void ReleaseCapture(ref VideoCapture? capture)
    {
        if (capture is not null)
        {
            capture.Release();
            capture.Dispose();
            capture = null;
        }
    }

    private void PushPreviewBitmap(Mat mat, string infoText)
    {
        if (IsDisposed || _workerCts.IsCancellationRequested)
        {
            return;
        }

        Bitmap bmp = BitmapConverter.ToBitmap(mat);
        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed)
                {
                    bmp.Dispose();
                    return;
                }

                Image? old = _previewBox.Image;
                _previewBox.Image = bmp;
                old?.Dispose();
                _faceInfoLabel.Text = infoText;
            });
        }
        catch
        {
            bmp.Dispose();
        }
    }

    private void UpdatePreviewStatus(string message)
    {
        if (IsDisposed || _workerCts.IsCancellationRequested)
        {
            return;
        }

        try
        {
            BeginInvoke(() =>
            {
                if (IsDisposed)
                {
                    return;
                }

                Image? old = _previewBox.Image;
                _previewBox.Image = null;
                old?.Dispose();
                _faceInfoLabel.Text = message;
            });
        }
        catch
        {
            // Ignore shutdown races.
        }
    }

    private void OnMonitorStatusChanged(object? sender, PresenceStatus status)
    {
        if (IsDisposed)
        {
            return;
        }

        try
        {
            BeginInvoke(() => ApplyStatusToUi(status));
        }
        catch
        {
            // Ignore shutdown races.
        }
    }

    private void ApplyStatusToUi(PresenceStatus status)
    {
        int barValue = status.TimeoutSeconds > 0
            ? Math.Clamp((int)Math.Round((status.SecondsRemaining / status.TimeoutSeconds) * 1000.0), 0, 1000)
            : 0;

        _countdownBar.Value = barValue;
        _countdownLabel.Text = $"{status.SecondsRemaining:0.0}s";

        bool wantBlackout = status.State == MonitorState.Blackout;
        if (wantBlackout && !_overlay.IsActive)
        {
            bool turnDisplayOff;
            lock (_settingsLock)
            {
                turnDisplayOff = _settings.BlackoutTurnsDisplayOff;
            }
            _overlay.Show(turnDisplayOff);
        }
        else if (!wantBlackout && _overlay.IsActive)
        {
            // Owner verified: bring the screen straight back. Otherwise (real lock / pause) leave it to Windows.
            _overlay.Hide(wakeDisplay: status.State == MonitorState.Monitoring);
        }

        switch (status.State)
        {
            case MonitorState.Blackout:
                _stateBadge.Text = "BLACKOUT — WATCHING";
                _stateBadge.ForeColor = Color.FromArgb(167, 139, 250);
                _trayIcon.Icon = _amberIcon;
                _trayIcon.Text = "FaceGuard — Blackout (watching for you)";
                break;

            case MonitorState.Monitoring:
                _stateBadge.Text = status.EnrolledFaceMatched ? "VERIFIED" : "ABSENT — COUNTING DOWN";
                _stateBadge.ForeColor = status.EnrolledFaceMatched
                    ? Color.FromArgb(34, 197, 94)
                    : Color.FromArgb(245, 158, 11);
                _enableSwitch.SetCheckedSilently(true);
                _switchStatusLabel.Text = "ON";
                _switchStatusLabel.ForeColor = Color.FromArgb(34, 197, 94);
                _toggleEnableButton.Text = "Disable";
                _toggleEnableButton.BackColor = Color.FromArgb(55, 65, 81);
                _trayPauseMenuItem.Text = "Disable FaceGuard";
                _trayIcon.Icon = status.EnrolledFaceMatched ? _greenIcon : _amberIcon;
                _trayIcon.Text = status.EnrolledFaceMatched
                    ? "FaceGuard — Enabled (Verified)"
                    : $"FaceGuard — Locking in {status.SecondsRemaining:0}s";
                break;

            case MonitorState.Paused:
                _stateBadge.Text = "DISABLED";
                _stateBadge.ForeColor = Color.FromArgb(148, 163, 184);
                _enableSwitch.SetCheckedSilently(false);
                _switchStatusLabel.Text = "OFF";
                _switchStatusLabel.ForeColor = Color.FromArgb(148, 163, 184);
                _toggleEnableButton.Text = "Enable";
                _toggleEnableButton.BackColor = Color.FromArgb(22, 163, 74);
                _trayPauseMenuItem.Text = "Enable FaceGuard";
                _trayIcon.Icon = _grayIcon;
                _trayIcon.Text = "FaceGuard — Disabled";
                break;

            case MonitorState.LockedBySystem:
                _stateBadge.Text = "SYSTEM LOCKED";
                _stateBadge.ForeColor = Color.FromArgb(248, 113, 113);
                _trayIcon.Icon = _grayIcon;
                _trayIcon.Text = "FaceGuard — Waiting for Windows Unlock";
                break;

            case MonitorState.Enrolling:
                _stateBadge.Text = "ENROLLING FACE";
                _stateBadge.ForeColor = Color.FromArgb(96, 165, 250);
                _trayIcon.Icon = _amberIcon;
                break;

            default:
                _stateBadge.Text = "ENROLLMENT NEEDED";
                _stateBadge.ForeColor = Color.FromArgb(245, 158, 11);
                _enableSwitch.SetCheckedSilently(false);
                _switchStatusLabel.Text = "OFF";
                _switchStatusLabel.ForeColor = Color.FromArgb(245, 158, 11);
                _toggleEnableButton.Text = "Enable";
                _toggleEnableButton.BackColor = Color.FromArgb(22, 163, 74);
                _trayPauseMenuItem.Text = "Enable FaceGuard";
                _trayIcon.Icon = _amberIcon;
                _trayIcon.Text = "FaceGuard — Enroll Face Required";
                break;
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            _monitor.NotifySessionLocked();
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            _monitor.NotifySessionUnlocked();
        }
    }

    private void OnEnrollClick(object? sender, EventArgs e)
    {
        if (_isEnrolling)
        {
            return;
        }

        _pendingEnrollmentSamples.Clear();
        _lastEnrollmentCaptureUtc = DateTimeOffset.MinValue;
        _isEnrolling = true;
        _enrollButton.Enabled = false;
        _enrollButton.Text = "Capturing...";
        _monitor.BeginEnrollment();
    }

    private void OnClearProfileClick(object? sender, EventArgs e)
    {
        if (!RequirePinIfConfigured("clear the enrolled face profile"))
        {
            return;
        }

        lock (_settingsLock)
        {
            _settings.EnrolledEmbeddings.Clear();
            _settingsStore.Save(_settings);
        }
        _monitor.EndEnrollment(hasEnrolledProfile: false, resumeMonitoring: false);
        RefreshProfileAndPinLabels();
    }

    private void OnEnableSwitchChanged(object? sender, EventArgs e)
    {
        ApplyProtectionEnabled(_enableSwitch.Checked);
    }

    private void OnToggleEnableClick(object? sender, EventArgs e)
    {
        ApplyProtectionEnabled(_monitor.State is not (MonitorState.Monitoring or MonitorState.Blackout));
    }

    private void ApplyProtectionEnabled(bool enable)
    {
        if (!enable)
        {
            if (_monitor.State is (MonitorState.Monitoring or MonitorState.Blackout) && !RequirePinIfConfigured("disable FaceGuard"))
            {
                _enableSwitch.SetCheckedSilently(true);
                return;
            }
            _monitor.SetEnabled(false);
            return;
        }

        if (!_settings.HasEnrolledProfile)
        {
            _enableSwitch.SetCheckedSilently(false);
            MessageBox.Show(this, "Please enroll your face before enabling FaceGuard.", "FaceGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _monitor.SetEnabled(true);
    }

    private void OnLockNowClick(object? sender, EventArgs e)
    {
        _monitor.TriggerManualLock();
    }

    private void OnSetPinClick(object? sender, EventArgs e)
    {
        if (_settings.HasPinConfigured && !RequirePinIfConfigured("change your fallback PIN"))
        {
            return;
        }

        string? newPin = PinPromptDialog.PromptNewPin(this);
        if (newPin is null)
        {
            return;
        }

        (string hash, string salt) = PinHelper.CreatePinHash(newPin);
        lock (_settingsLock)
        {
            _settings.PinHashBase64 = hash;
            _settings.PinSaltBase64 = salt;
            _settingsStore.Save(_settings);
        }
        RefreshProfileAndPinLabels();
    }

    private void OnRemovePinClick(object? sender, EventArgs e)
    {
        if (!_settings.HasPinConfigured)
        {
            return;
        }

        if (!RequirePinIfConfigured("remove your fallback PIN"))
        {
            return;
        }

        lock (_settingsLock)
        {
            _settings.PinHashBase64 = null;
            _settings.PinSaltBase64 = null;
            _settingsStore.Save(_settings);
        }
        RefreshProfileAndPinLabels();
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        float threshold = _thresholdTrack.Value / 100f;
        _thresholdValueLabel.Text = $"{threshold:0.00}";

        int timeout = (int)_timeoutInput.Value;
        bool hasProfile;
        lock (_settingsLock)
        {
            _settings.AbsenceTimeoutSeconds = timeout;
            _settings.RecognitionThreshold = threshold;
            _settings.StartMonitoringOnLaunch = _startMonitoringCheck.Checked;
            _settings.StartMinimizedToTray = _startMinimizedCheck.Checked;
            _settingsStore.Save(_settings);
            hasProfile = _settings.HasEnrolledProfile;
        }

        _monitor.Configure(timeout, hasProfile);
    }

    private void OnAlertSettingsChanged(object? sender, EventArgs e)
    {
        bool blackoutEnabled = _blackoutCheck.Checked;
        int maxMinutes = (int)_maxBlackoutInput.Value;
        lock (_settingsLock)
        {
            _settings.BlackoutModeEnabled = blackoutEnabled;
            _settings.BlackoutTurnsDisplayOff = _displayOffCheck.Checked;
            _settings.MaxBlackoutMinutes = maxMinutes;
            _settings.TelegramAlertsEnabled = _telegramCheck.Checked;
            _settings.TelegramBotTokenProtected = SecretProtector.Protect(_telegramTokenBox.Text);
            _settings.TelegramChatId = _telegramChatIdBox.Text;
            _settingsStore.Save(_settings);
        }
        _displayOffCheck.Enabled = blackoutEnabled;
        _maxBlackoutInput.Enabled = blackoutEnabled;
        _monitor.ConfigureBlackout(blackoutEnabled, maxMinutes);
    }

    private async void OnDetectChatIdClick(object? sender, EventArgs e)
    {
        string token = _telegramTokenBox.Text.Trim();
        if (!TelegramNotifier.LooksLikeBotToken(token))
        {
            SetTelegramStatus("Paste your bot token first (from @BotFather, looks like 123456:ABC...).", isError: true);
            return;
        }

        _detectChatIdButton.Enabled = false;
        SetTelegramStatus("Looking for your chat...", isError: false);
        try
        {
            (string ChatId, string Name)? chat = await TelegramNotifier.FindLatestChatAsync(token);
            if (chat is null)
            {
                SetTelegramStatus("No messages found. Open your bot in Telegram, press Start (or send it any message), then click Detect Chat ID again.", isError: true);
                return;
            }

            _telegramChatIdBox.Text = chat.Value.ChatId;
            SetTelegramStatus($"Found chat with {chat.Value.Name} (ID {chat.Value.ChatId}). Click Send Test Message to confirm.", isError: false);
        }
        catch (Exception ex)
        {
            SetTelegramStatus(ex.Message, isError: true);
        }
        finally
        {
            _detectChatIdButton.Enabled = true;
        }
    }

    private async void OnSendTestClick(object? sender, EventArgs e)
    {
        string token = _telegramTokenBox.Text.Trim();
        string chatId = _telegramChatIdBox.Text.Trim();
        if (!TelegramNotifier.LooksLikeBotToken(token) || chatId.Length == 0)
        {
            SetTelegramStatus("Enter both the bot token and the chat ID first.", isError: true);
            return;
        }

        _sendTestButton.Enabled = false;
        SetTelegramStatus("Sending test message...", isError: false);
        try
        {
            await TelegramNotifier.SendMessageAsync(token, chatId, $"✅ FaceGuard on {Environment.MachineName} is connected. Intruder photos will be sent here.");
            SetTelegramStatus("Test message sent. Check Telegram.", isError: false);
        }
        catch (Exception ex)
        {
            SetTelegramStatus(ex.Message, isError: true);
        }
        finally
        {
            _sendTestButton.Enabled = true;
        }
    }

    private void SetTelegramStatus(string text, bool isError)
    {
        _telegramStatusLabel.Text = text;
        _telegramStatusLabel.ForeColor = isError ? Color.FromArgb(248, 113, 113) : Color.FromArgb(134, 239, 172);
    }

    private void OnCameraIndexChanged(object? sender, EventArgs e)
    {
        int newIdx = (int)_cameraIndexInput.Value;
        lock (_settingsLock)
        {
            _settings.CameraIndex = newIdx;
            _settingsStore.Save(_settings);
        }
        _activeCameraIndex = newIdx;
        _cameraRestartRequested = true;
    }

    private void OnStartupCheckChanged(object? sender, EventArgs e)
    {
        bool enabled = _startWithWindowsCheck.Checked;
        StartupManager.SetEnabled(enabled);
        lock (_settingsLock)
        {
            _settings.StartWithWindows = enabled;
            _settingsStore.Save(_settings);
        }
    }

    private void OnExitMenuClick(object? sender, EventArgs e)
    {
        if (!RequirePinIfConfigured("exit FaceGuard"))
        {
            return;
        }
        _allowExit = true;
        Close();
    }

    private bool RequirePinIfConfigured(string actionDescription)
    {
        string? hash;
        string? salt;
        lock (_settingsLock)
        {
            if (!_settings.HasPinConfigured)
            {
                return true;
            }
            hash = _settings.PinHashBase64;
            salt = _settings.PinSaltBase64;
        }

        if (!Visible)
        {
            RestoreFromTray();
        }

        return PinPromptDialog.PromptVerify(this, pin => PinHelper.VerifyPin(pin, hash, salt), actionDescription);
    }

    private void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = FormWindowState.Normal;
        Activate();
    }

    private void RefreshProfileAndPinLabels()
    {
        int sampleCount;
        bool hasPin;
        lock (_settingsLock)
        {
            sampleCount = _settings.EnrolledEmbeddings.Count;
            hasPin = _settings.HasPinConfigured;
        }

        _enrollmentStatusLabel.Text = sampleCount > 0
            ? $"Profile enrolled ({sampleCount} face samples saved)"
            : "No face enrolled yet";
        _enrollButton.Text = sampleCount > 0 ? "Re-Enroll Face (5 Samples)" : "Enroll Face (5 Samples)";
        _clearProfileButton.Enabled = sampleCount > 0;

        _pinStatusLabel.Text = hasPin
            ? "Fallback PIN: Configured (protects Pause / Clear / Exit)"
            : "Fallback PIN: Not configured";
        _removePinButton.Enabled = hasPin;
    }

    private static Panel CreateCard(int width, int height) => new()
    {
        Size = new System.Drawing.Size(width, height),
        BackColor = Color.FromArgb(31, 41, 55),
        Margin = new Padding(0, 0, 0, 12)
    };

    private static Button CreateActionButton(string text, Color backColor, int x, int y, int width)
    {
        var button = new Button
        {
            Text = text,
            Location = new System.Drawing.Point(x, y),
            Size = new System.Drawing.Size(width, 34),
            FlatStyle = FlatStyle.Flat,
            BackColor = backColor,
            ForeColor = Color.White,
            Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderSize = 0;
        return button;
    }
}
