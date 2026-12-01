using FaceGuard.Services;
using Xunit;

namespace FaceGuard.Tests;

public class BlackoutTests
{
    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(double seconds) => _now = _now.AddSeconds(seconds);
    }

    private sealed class CountingLocker : IWorkstationLocker
    {
        public int LockCount { get; private set; }
        public bool Lock()
        {
            LockCount++;
            return true;
        }
    }

    private static (PresenceMonitorService Monitor, ManualClock Clock, CountingLocker Locker) CreateInBlackout()
    {
        var clock = new ManualClock();
        var locker = new CountingLocker();
        var monitor = new PresenceMonitorService(locker, clock, timeoutSeconds: 15, hasEnrolledProfile: true);
        monitor.ConfigureBlackout(enabled: true, maxBlackoutMinutes: 10);
        monitor.StartMonitoring();

        clock.Advance(16);
        monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(MonitorState.Blackout, monitor.State);
        Assert.Equal(0, locker.LockCount);
        return (monitor, clock, locker);
    }

    [Fact]
    public void Absence_EntersBlackout_InsteadOfLocking()
    {
        CreateInBlackout();
    }

    [Fact]
    public void BlackoutDisabled_LocksAsBefore()
    {
        var clock = new ManualClock();
        var locker = new CountingLocker();
        var monitor = new PresenceMonitorService(locker, clock, 15, true);
        monitor.ConfigureBlackout(enabled: false, maxBlackoutMinutes: 10);
        monitor.StartMonitoring();

        clock.Advance(16);
        monitor.EvaluateFrame(false, false, 0f);

        Assert.Equal(MonitorState.LockedBySystem, monitor.State);
        Assert.Equal(1, locker.LockCount);
    }

    [Fact]
    public void OwnerReturn_RequiresTwoMatchedFrames_ThenResumesMonitoring()
    {
        var (monitor, clock, locker) = CreateInBlackout();

        clock.Advance(0.25);
        monitor.EvaluateFrame(true, true, 0.8f);
        Assert.Equal(MonitorState.Blackout, monitor.State);

        clock.Advance(0.25);
        PresenceStatus status = monitor.EvaluateFrame(true, true, 0.8f);
        Assert.Equal(MonitorState.Monitoring, monitor.State);
        Assert.False(status.IntruderDetected);
        Assert.Equal(0, locker.LockCount);
    }

    [Fact]
    public void UnknownFace_ForTwoSeconds_FlagsIntruderAndLocks()
    {
        var (monitor, clock, locker) = CreateInBlackout();
        string? reason = null;
        monitor.BlackoutEscalated += (_, r) => reason = r;

        monitor.EvaluateFrame(true, false, 0.1f);
        clock.Advance(1.0);
        Assert.False(monitor.EvaluateFrame(true, false, 0.1f).IntruderDetected);
        clock.Advance(1.0);
        PresenceStatus status = monitor.EvaluateFrame(true, false, 0.1f);

        Assert.True(status.IntruderDetected);
        Assert.Equal(MonitorState.LockedBySystem, monitor.State);
        Assert.Equal(1, locker.LockCount);
        Assert.NotNull(reason);
    }

    [Fact]
    public void UnknownFaceBriefly_ThenOwner_DoesNotLock()
    {
        var (monitor, clock, locker) = CreateInBlackout();

        monitor.EvaluateFrame(true, false, 0.3f);
        clock.Advance(1.5);
        monitor.EvaluateFrame(true, true, 0.7f);
        clock.Advance(1.0);
        monitor.EvaluateFrame(true, true, 0.7f);

        Assert.Equal(MonitorState.Monitoring, monitor.State);
        Assert.Equal(0, locker.LockCount);
    }

    [Fact]
    public void InputWithoutOwner_LocksAfterGracePeriod()
    {
        var (monitor, clock, locker) = CreateInBlackout();

        monitor.NotifyBlackoutInput();
        clock.Advance(2.0);
        monitor.EvaluateTimers();
        Assert.Equal(MonitorState.Blackout, monitor.State);

        clock.Advance(1.5);
        monitor.EvaluateTimers();
        Assert.Equal(MonitorState.LockedBySystem, monitor.State);
        Assert.Equal(1, locker.LockCount);
    }

    [Fact]
    public void InputThenOwnerVerifiedWithinGrace_DoesNotLock()
    {
        var (monitor, clock, locker) = CreateInBlackout();

        monitor.NotifyBlackoutInput();
        clock.Advance(0.5);
        monitor.EvaluateFrame(true, true, 0.7f);
        clock.Advance(0.25);
        monitor.EvaluateFrame(true, true, 0.7f);
        clock.Advance(5);
        monitor.EvaluateTimers();

        Assert.Equal(MonitorState.Monitoring, monitor.State);
        Assert.Equal(0, locker.LockCount);
    }

    [Fact]
    public void MaxBlackoutDuration_EscalatesToLock()
    {
        var (monitor, clock, locker) = CreateInBlackout();

        clock.Advance(9 * 60);
        monitor.EvaluateTimers();
        Assert.Equal(MonitorState.Blackout, monitor.State);

        clock.Advance(61);
        monitor.EvaluateTimers();
        Assert.Equal(MonitorState.LockedBySystem, monitor.State);
        Assert.Equal(1, locker.LockCount);
    }

    [Fact]
    public void CameraLoss_EscalatesOnlyFromBlackout()
    {
        var (monitor, _, locker) = CreateInBlackout();
        monitor.EscalateBlackout("camera");
        Assert.Equal(MonitorState.LockedBySystem, monitor.State);
        Assert.Equal(1, locker.LockCount);

        monitor.EscalateBlackout("camera");
        Assert.Equal(1, locker.LockCount);
    }

    [Fact]
    public void BlackoutKeepsCameraRunning_AndUnlockResumesMonitoring()
    {
        var (monitor, _, _) = CreateInBlackout();
        Assert.True(monitor.ShouldCaptureCamera);

        monitor.NotifySessionLocked();
        Assert.False(monitor.ShouldCaptureCamera);

        monitor.NotifySessionUnlocked();
        Assert.Equal(MonitorState.Monitoring, monitor.State);
    }

    [Fact]
    public void TelegramTokenShape_IsValidated()
    {
        Assert.True(TelegramNotifier.LooksLikeBotToken("123456789:AAHk-abcDEF_ghi"));
        Assert.False(TelegramNotifier.LooksLikeBotToken("no-colon"));
        Assert.False(TelegramNotifier.LooksLikeBotToken("123: has space"));
        Assert.False(TelegramNotifier.LooksLikeBotToken(null));
    }

    [Fact]
    public void SecretProtector_RoundTrips()
    {
        string? cipher = SecretProtector.Protect("123:secret");
        Assert.NotNull(cipher);
        Assert.DoesNotContain("secret", cipher);
        Assert.Equal("123:secret", SecretProtector.Unprotect(cipher));
        Assert.Null(SecretProtector.Unprotect("not-base64!"));
    }
}
