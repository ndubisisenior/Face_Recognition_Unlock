using FaceGuard.Services;
using Xunit;

namespace FaceGuard.Tests;

public class PresenceMonitorServiceTests
{
    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class FakeLocker : IWorkstationLocker
    {
        public int LockCount { get; private set; }
        public bool Lock()
        {
            LockCount++;
            return true;
        }
    }

    [Fact]
    public void LocksAfter15SecondsWhenEnrolledFaceNotSeen()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var locker = new FakeLocker();
        var monitor = new PresenceMonitorService(locker, clock, timeoutSeconds: 15, hasEnrolledProfile: true);
        monitor.StartMonitoring();

        clock.Advance(TimeSpan.FromSeconds(14));
        PresenceStatus before = monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(0, locker.LockCount);
        Assert.Equal(MonitorState.Monitoring, before.State);
        Assert.Equal(1.0, before.SecondsRemaining, precision: 2);

        clock.Advance(TimeSpan.FromSeconds(1));
        PresenceStatus after = monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(1, locker.LockCount);
        Assert.Equal(MonitorState.LockedBySystem, after.State);
        Assert.False(monitor.ShouldCaptureCamera);
    }

    [Fact]
    public void UnrecognizedFaceDoesNotResetAbsenceTimer()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var locker = new FakeLocker();
        var monitor = new PresenceMonitorService(locker, clock, timeoutSeconds: 15, hasEnrolledProfile: true);
        monitor.StartMonitoring();

        clock.Advance(TimeSpan.FromSeconds(15));
        PresenceStatus status = monitor.EvaluateFrame(faceDetected: true, enrolledFaceMatched: false, bestSimilarity: 0.25f);

        Assert.Equal(1, locker.LockCount);
        Assert.Equal(MonitorState.LockedBySystem, status.State);
    }

    [Fact]
    public void EnrolledFaceResetsCountdown()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var locker = new FakeLocker();
        var monitor = new PresenceMonitorService(locker, clock, timeoutSeconds: 15, hasEnrolledProfile: true);
        monitor.StartMonitoring();

        clock.Advance(TimeSpan.FromSeconds(14));
        monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);

        // User returns at 14s
        PresenceStatus seen = monitor.EvaluateFrame(faceDetected: true, enrolledFaceMatched: true, bestSimilarity: 0.72f);
        Assert.Equal(15.0, seen.SecondsRemaining, precision: 2);
        Assert.Equal(0, locker.LockCount);

        // Another 14s absence should still not lock yet
        clock.Advance(TimeSpan.FromSeconds(14));
        monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(0, locker.LockCount);

        // 1 more second -> locks
        clock.Advance(TimeSpan.FromSeconds(1));
        monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(1, locker.LockCount);
    }

    [Fact]
    public void SessionLockReleasesCameraAndUnlockResumesWithFreshTimer()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var locker = new FakeLocker();
        var monitor = new PresenceMonitorService(locker, clock, timeoutSeconds: 15, hasEnrolledProfile: true);
        monitor.StartMonitoring();

        clock.Advance(TimeSpan.FromSeconds(10));
        monitor.NotifySessionLocked();
        Assert.Equal(MonitorState.LockedBySystem, monitor.State);
        Assert.False(monitor.ShouldCaptureCamera);

        clock.Advance(TimeSpan.FromMinutes(30));
        monitor.NotifySessionUnlocked();
        Assert.Equal(MonitorState.Monitoring, monitor.State);
        Assert.True(monitor.ShouldCaptureCamera);

        // Must have a full fresh 15s grace period after unlock
        clock.Advance(TimeSpan.FromSeconds(10));
        PresenceStatus status = monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(0, locker.LockCount);
        Assert.Equal(5.0, status.SecondsRemaining, precision: 2);
    }

    [Fact]
    public void PausedStateRemainsPausedAcrossSessionLockAndUnlock()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var locker = new FakeLocker();
        var monitor = new PresenceMonitorService(locker, clock, timeoutSeconds: 15, hasEnrolledProfile: true);
        monitor.StartMonitoring();
        monitor.Pause();

        monitor.NotifySessionLocked();
        monitor.NotifySessionUnlocked();

        Assert.Equal(MonitorState.Paused, monitor.State);
        Assert.False(monitor.ShouldCaptureCamera);
        Assert.False(monitor.IsEnabled);
    }

    [Fact]
    public void SetEnabledTogglesMonitoringAndCameraCapture()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var locker = new FakeLocker();
        var monitor = new PresenceMonitorService(locker, clock, timeoutSeconds: 15, hasEnrolledProfile: true);

        monitor.SetEnabled(true);
        Assert.True(monitor.IsEnabled);
        Assert.Equal(MonitorState.Monitoring, monitor.State);
        Assert.True(monitor.ShouldCaptureCamera);

        monitor.SetEnabled(false);
        Assert.False(monitor.IsEnabled);
        Assert.Equal(MonitorState.Paused, monitor.State);
        Assert.False(monitor.ShouldCaptureCamera);

        // Elapsed time while disabled must not lock the workstation
        clock.Advance(TimeSpan.FromSeconds(60));
        monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(0, locker.LockCount);

        // Re-enabling starts a fresh 15-second countdown
        monitor.SetEnabled(true);
        Assert.True(monitor.IsEnabled);
        clock.Advance(TimeSpan.FromSeconds(14));
        PresenceStatus status = monitor.EvaluateFrame(faceDetected: false, enrolledFaceMatched: false, bestSimilarity: 0f);
        Assert.Equal(0, locker.LockCount);
        Assert.Equal(1.0, status.SecondsRemaining, precision: 2);
    }
}
