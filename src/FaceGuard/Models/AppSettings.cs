using System.Text.Json.Serialization;

namespace FaceGuard.Models;

/// <summary>
/// Persisted configuration, enrolled face embeddings, and optional fallback PIN hash.
/// </summary>
public sealed class AppSettings
{
    public int AbsenceTimeoutSeconds { get; set; } = 15;
    public float RecognitionThreshold { get; set; } = 0.42f;
    public float DetectionConfidenceThreshold { get; set; } = 0.70f;
    public int CameraIndex { get; set; } = 0;
    public int PollIntervalMs { get; set; } = 250;
    public string EnrolledName { get; set; } = "Owner";
    public List<float[]> EnrolledEmbeddings { get; set; } = [];
    public string? PinHashBase64 { get; set; }
    public string? PinSaltBase64 { get; set; }
    public bool StartMonitoringOnLaunch { get; set; } = true;
    public bool StartMinimizedToTray { get; set; } = false;
    public bool StartWithWindows { get; set; } = false;

    [JsonIgnore]
    public bool HasEnrolledProfile => EnrolledEmbeddings.Count > 0;

    [JsonIgnore]
    public bool HasPinConfigured =>
        !string.IsNullOrWhiteSpace(PinHashBase64) &&
        !string.IsNullOrWhiteSpace(PinSaltBase64);

    public void Normalize()
    {
        AbsenceTimeoutSeconds = Math.Clamp(AbsenceTimeoutSeconds, 5, 300);
        RecognitionThreshold = Math.Clamp(RecognitionThreshold, 0.20f, 0.90f);
        DetectionConfidenceThreshold = Math.Clamp(DetectionConfidenceThreshold, 0.30f, 0.98f);
        CameraIndex = Math.Max(0, CameraIndex);
        PollIntervalMs = Math.Clamp(PollIntervalMs, 100, 2000);
        if (string.IsNullOrWhiteSpace(EnrolledName))
        {
            EnrolledName = "Owner";
        }
        EnrolledEmbeddings ??= [];
    }
}
