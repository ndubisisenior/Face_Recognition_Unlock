namespace FaceGuard.Services;

public enum MonitorState
{
    Idle,
    Monitoring,
    Paused,
    LockedBySystem,
    Enrolling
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
    DateTimeOffset Timestamp);

/// <summary>
/// Tracks continuous absence of the enrolled face and locks the Windows workstation
/// once the configured timeout (default 15 seconds) elapses.
/// </summary>
public sealed class PresenceMonitorService
{
    private readonly IWorkstationLocker _locker;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();

    private MonitorState _state = MonitorState.Idle;
    private MonitorState _stateBeforeLock = MonitorState.Monitoring;
    private int _timeoutSeconds;
    private bool _hasEnrolledProfile;
    private DateTimeOffset _lastSeenEnrolledFaceUtc;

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
                return _state is MonitorState.Monitoring or MonitorState.Enrolling or MonitorState.Idle;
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
    /// Evaluates one frame's recognition result against the 15-second absence timer.
    /// </summary>
    public PresenceStatus EvaluateFrame(bool faceDetected, bool enrolledFaceMatched, float bestSimilarity)
    {
        PresenceStatus snapshot;
        bool shouldLock = false;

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
                        _stateBeforeLock = MonitorState.Monitoring;
                        _state = MonitorState.LockedBySystem;
                        shouldLock = true;
                    }
                }
            }
            else if (_state == MonitorState.Idle || _state == MonitorState.Enrolling)
            {
                _lastSeenEnrolledFaceUtc = now;
            }

            snapshot = BuildStatusLocked(faceDetected, enrolledFaceMatched, bestSimilarity);
        }

        StatusChanged?.Invoke(this, snapshot);

        if (shouldLock)
        {
            _locker.Lock();
            WorkstationLockTriggered?.Invoke(this, EventArgs.Empty);
        }

        return snapshot;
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
        else if (_state == MonitorState.LockedBySystem)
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
