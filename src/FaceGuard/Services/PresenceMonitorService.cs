namespace FaceGuard.Services;

public enum MonitorState
{
    Idle,
    Monitoring,
    Paused,
    LockedBySystem,
    Enrolling,
    /// <summary>Owner absent: screen is blacked out but the camera keeps watching.</summary>
    Blackout
}

public interface IWorkstationLocker
{
    bool Lock();
}

public sealed record PresenceStatus(
    MonitorState State,
    double SecondsRemaining,
    int TimeoutSeconds,
    bool FaceDetected,
    bool EnrolledFaceMatched,
    float BestSimilarity,
    DateTimeOffset Timestamp,
    bool IntruderDetected = false);

/// <summary>
/// Tracks continuous absence of the enrolled face. Once the configured timeout (default 15 seconds)
/// elapses it either blacks out the screen while continuing to watch (blackout mode) or locks the
/// Windows workstation. From blackout, the verified owner returning restores the session instantly,
/// while an unrecognized face, keyboard/mouse input without the owner, or an over-long blackout
/// escalates to a real Windows lock.
/// </summary>
public sealed class PresenceMonitorService
{
    /// <summary>How long an unrecognized face must stay in view during blackout before it counts as an intruder.</summary>
    public const double IntruderConfirmSeconds = 2.0;
    /// <summary>How long after keyboard/mouse input during blackout the owner has to be verified before a real lock.</summary>
    public const double InputGraceSeconds = 3.0;
    /// <summary>Consecutive matched frames required to leave blackout (guards against a one-frame false match).</summary>
    public const int OwnerConfirmFrames = 2;

    private readonly IWorkstationLocker _locker;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();

    private MonitorState _state = MonitorState.Idle;
    private MonitorState _stateBeforeLock = MonitorState.Monitoring;
    private int _timeoutSeconds;
    private bool _hasEnrolledProfile;
    private DateTimeOffset _lastSeenEnrolledFaceUtc;

    private bool _blackoutEnabled;
    private int _maxBlackoutSeconds = 600;
    private DateTimeOffset _blackoutStartedUtc;
    private DateTimeOffset? _unknownFaceSinceUtc;
    private DateTimeOffset? _inputSinceUtc;
    private int _consecutiveOwnerFrames;

    public PresenceMonitorService(
        IWorkstationLocker locker,
        TimeProvider? timeProvider = null,
        int timeoutSeconds = 15,
        bool hasEnrolledProfile = false)
    {
        _locker = locker ?? throw new ArgumentNullException(nameof(locker));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _timeoutSeconds = Math.Clamp(timeoutSeconds, 5, 300);
        _hasEnrolledProfile = hasEnrolledProfile;
        _lastSeenEnrolledFaceUtc = _timeProvider.GetUtcNow();
    }

    public event EventHandler<PresenceStatus>? StatusChanged;
    public event EventHandler? WorkstationLockTriggered;
    /// <summary>Raised with a human-readable reason when a blackout escalates to a real Windows lock.</summary>
    public event EventHandler<string>? BlackoutEscalated;

    public MonitorState State
    {
        get { lock (_sync) return _state; }
    }

    public bool IsEnabled
    {
        get
        {
            lock (_sync)
            {
                return _state != MonitorState.Paused &&
                       !(_state == MonitorState.LockedBySystem && _stateBeforeLock == MonitorState.Paused);
            }
        }
    }

    public bool ShouldCaptureCamera
    {
        get
        {
            lock (_sync)
            {
                return _state is MonitorState.Monitoring or MonitorState.Enrolling or MonitorState.Idle or MonitorState.Blackout;
            }
        }
    }

    public void Configure(int timeoutSeconds, bool hasEnrolledProfile)
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            _timeoutSeconds = Math.Clamp(timeoutSeconds, 5, 300);
            _hasEnrolledProfile = hasEnrolledProfile;
            if (_state == MonitorState.Idle && _hasEnrolledProfile)
            {
                _state = MonitorState.Monitoring;
                _lastSeenEnrolledFaceUtc = _timeProvider.GetUtcNow();
            }
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
    }

    public void ConfigureBlackout(bool enabled, int maxBlackoutMinutes)
    {
        lock (_sync)
        {
            _blackoutEnabled = enabled;
            _maxBlackoutSeconds = Math.Clamp(maxBlackoutMinutes, 1, 120) * 60;
        }
    }

    public void StartMonitoring()
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            _lastSeenEnrolledFaceUtc = _timeProvider.GetUtcNow();
            _state = _hasEnrolledProfile ? MonitorState.Monitoring : MonitorState.Idle;
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
    }

    public void Pause()
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            if (_state != MonitorState.LockedBySystem)
            {
                _state = MonitorState.Paused;
            }
            else
            {
                _stateBeforeLock = MonitorState.Paused;
            }
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
    }

    public void Resume()
    {
        StartMonitoring();
    }

    public void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            Resume();
        }
        else
        {
            Pause();
        }
    }

    public void BeginEnrollment()
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            _state = MonitorState.Enrolling;
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
    }

    public void EndEnrollment(bool hasEnrolledProfile, bool resumeMonitoring = true)
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            _hasEnrolledProfile = hasEnrolledProfile;
            _lastSeenEnrolledFaceUtc = _timeProvider.GetUtcNow();
            _state = resumeMonitoring && _hasEnrolledProfile
                ? MonitorState.Monitoring
                : MonitorState.Idle;
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
    }

    public void NotifySessionLocked()
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            if (_state != MonitorState.LockedBySystem)
            {
                _stateBeforeLock = _state == MonitorState.Paused ? MonitorState.Paused : MonitorState.Monitoring;
                _state = MonitorState.LockedBySystem;
            }
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
    }

    public void NotifySessionUnlocked()
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            _lastSeenEnrolledFaceUtc = _timeProvider.GetUtcNow();
            if (_stateBeforeLock == MonitorState.Paused)
            {
                _state = MonitorState.Paused;
            }
            else
            {
                _state = _hasEnrolledProfile ? MonitorState.Monitoring : MonitorState.Idle;
            }
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
    }

    public void TriggerManualLock()
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            _stateBeforeLock = _state == MonitorState.Paused ? MonitorState.Paused : MonitorState.Monitoring;
            _state = MonitorState.LockedBySystem;
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        StatusChanged?.Invoke(this, snapshot);
        _locker.Lock();
        WorkstationLockTriggered?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Records keyboard/mouse activity seen while blacked out. If the owner is not verified within
    /// <see cref="InputGraceSeconds"/>, the next <see cref="EvaluateTimers"/> call locks Windows.
    /// </summary>
    public void NotifyBlackoutInput()
    {
        lock (_sync)
        {
            if (_state == MonitorState.Blackout)
            {
                _inputSinceUtc ??= _timeProvider.GetUtcNow();
            }
        }
    }

    /// <summary>Immediately turns an active blackout into a real Windows lock (e.g. the camera became unavailable).</summary>
    public void EscalateBlackout(string reason)
    {
        PresenceStatus snapshot;
        lock (_sync)
        {
            if (_state != MonitorState.Blackout)
            {
                return;
            }
            EnterSystemLockLocked();
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        CompleteEscalation(snapshot, reason);
    }

    /// <summary>
    /// Time-based checks that must run even when no camera frames arrive: the input grace period and
    /// the maximum blackout duration. Call periodically (e.g. every 250 ms).
    /// </summary>
    public void EvaluateTimers()
    {
        PresenceStatus snapshot;
        string? reason;
        lock (_sync)
        {
            if (_state != MonitorState.Blackout)
            {
                return;
            }
            reason = CheckBlackoutLimitsLocked(_timeProvider.GetUtcNow());
            if (reason is null)
            {
                return;
            }
            snapshot = BuildStatusLocked(false, false, 0f);
        }
        CompleteEscalation(snapshot, reason);
    }

    /// <summary>
    /// Evaluates one frame's recognition result against the absence timer and, during blackout,
    /// against owner-return / intruder detection.
    /// </summary>
    public PresenceStatus EvaluateFrame(bool faceDetected, bool enrolledFaceMatched, float bestSimilarity)
    {
        PresenceStatus snapshot;
        bool shouldLock = false;
        string? escalationReason = null;
        bool intruder = false;

        lock (_sync)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();

            if (_state == MonitorState.Monitoring && _hasEnrolledProfile)
            {
                if (enrolledFaceMatched)
                {
                    _lastSeenEnrolledFaceUtc = now;
                }
                else
                {
                    double elapsed = (now - _lastSeenEnrolledFaceUtc).TotalSeconds;
                    if (elapsed >= _timeoutSeconds)
                    {
                        if (_blackoutEnabled)
                        {
                            EnterBlackoutLocked(now);
                        }
                        else
                        {
                            EnterSystemLockLocked();
                            shouldLock = true;
                        }
                    }
                }
            }
            else if (_state == MonitorState.Blackout)
            {
                if (enrolledFaceMatched)
                {
                    _unknownFaceSinceUtc = null;
                    _consecutiveOwnerFrames++;
                    if (_consecutiveOwnerFrames >= OwnerConfirmFrames)
                    {
                        _state = MonitorState.Monitoring;
                        _lastSeenEnrolledFaceUtc = now;
                    }
                }
                else
                {
                    _consecutiveOwnerFrames = 0;
                    if (faceDetected)
                    {
                        _unknownFaceSinceUtc ??= now;
                        if ((now - _unknownFaceSinceUtc.Value).TotalSeconds >= IntruderConfirmSeconds)
                        {
                            intruder = true;
                            escalationReason = "Unrecognized face detected during blackout";
                            EnterSystemLockLocked();
                        }
                    }
                    else
                    {
                        _unknownFaceSinceUtc = null;
                    }

                    if (escalationReason is null)
                    {
                        escalationReason = CheckBlackoutLimitsLocked(now);
                    }
                }
            }
            else if (_state == MonitorState.Idle || _state == MonitorState.Enrolling)
            {
                _lastSeenEnrolledFaceUtc = now;
            }

            snapshot = BuildStatusLocked(faceDetected, enrolledFaceMatched, bestSimilarity) with { IntruderDetected = intruder };
        }

        if (escalationReason is not null)
        {
            CompleteEscalation(snapshot, escalationReason);
            return snapshot;
        }

        StatusChanged?.Invoke(this, snapshot);

        if (shouldLock)
        {
            _locker.Lock();
            WorkstationLockTriggered?.Invoke(this, EventArgs.Empty);
        }

        return snapshot;
    }

    private void EnterBlackoutLocked(DateTimeOffset now)
    {
        _state = MonitorState.Blackout;
        _blackoutStartedUtc = now;
        _unknownFaceSinceUtc = null;
        _inputSinceUtc = null;
        _consecutiveOwnerFrames = 0;
    }

    private void EnterSystemLockLocked()
    {
        _stateBeforeLock = MonitorState.Monitoring;
        _state = MonitorState.LockedBySystem;
    }

    /// <summary>Returns an escalation reason (and switches to LockedBySystem) if a blackout limit was exceeded.</summary>
    private string? CheckBlackoutLimitsLocked(DateTimeOffset now)
    {
        string? reason = null;
        if (_inputSinceUtc is { } inputAt && (now - inputAt).TotalSeconds >= InputGraceSeconds)
        {
            reason = "Keyboard/mouse used without the owner's face";
        }
        else if ((now - _blackoutStartedUtc).TotalSeconds >= _maxBlackoutSeconds)
        {
            reason = "Maximum blackout duration reached";
        }

        if (reason is not null)
        {
            EnterSystemLockLocked();
        }
        return reason;
    }

    private void CompleteEscalation(PresenceStatus snapshot, string reason)
    {
        StatusChanged?.Invoke(this, snapshot);
        _locker.Lock();
        WorkstationLockTriggered?.Invoke(this, EventArgs.Empty);
        BlackoutEscalated?.Invoke(this, reason);
    }

    private PresenceStatus BuildStatusLocked(bool faceDetected, bool enrolledFaceMatched, float bestSimilarity)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        double remaining = _timeoutSeconds;

        if (_state == MonitorState.Monitoring && _hasEnrolledProfile && !enrolledFaceMatched)
        {
            double elapsed = Math.Max(0, (now - _lastSeenEnrolledFaceUtc).TotalSeconds);
            remaining = Math.Max(0, _timeoutSeconds - elapsed);
        }
        else if (_state is MonitorState.LockedBySystem or MonitorState.Blackout)
        {
            remaining = 0;
        }

        return new PresenceStatus(
            _state,
            remaining,
            _timeoutSeconds,
            faceDetected,
            enrolledFaceMatched,
            bestSimilarity,
            now);
    }
}
