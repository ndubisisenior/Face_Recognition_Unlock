using OpenCvSharp;

namespace FaceGuard.Vision;

/// <summary>
/// Represents a single detected face with bounding box, confidence score, and 5 facial landmarks.
/// Landmarks order: right eye, left eye, nose tip, right mouth corner, left mouth corner.
/// </summary>
public sealed record FaceDetection(
    Rect2f BoundingBox,
    float Confidence,
    Point2f[] Landmarks);
