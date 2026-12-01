using FaceGuard.Vision;
using OpenCvSharp;
using Xunit;

namespace FaceGuard.Tests;

public class VisionPipelineTests
{
    private static string ModelsDir =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "models"));

    [Fact]
    public void YuNetAndSFaceRunOnSyntheticFrameWithoutErrors()
    {
        string yunetPath = Path.Combine(ModelsDir, "face_detection_yunet_2023mar.onnx");
        string sfacePath = Path.Combine(ModelsDir, "face_recognition_sface_2021dec.onnx");

        using var detector = new YuNetDetector(yunetPath);
        using var recognizer = new SFaceRecognizer(sfacePath);

        using var blank = new Mat(480, 640, MatType.CV_8UC3, Scalar.Black);
        List<FaceDetection> detections = detector.Detect(blank, scoreThreshold: 0.70f);
        Assert.Empty(detections);

        var syntheticDetection = new FaceDetection(
            new Rect2f(200, 120, 180, 220),
            0.95f,
            [
                new Point2f(250, 190),
                new Point2f(330, 190),
                new Point2f(290, 235),
                new Point2f(255, 285),
                new Point2f(325, 285)
            ]);

        float[] embedding = recognizer.ExtractEmbedding(blank, syntheticDetection);
        Assert.Equal(128, embedding.Length);

        float selfSim = SFaceRecognizer.CosineSimilarity(embedding, embedding);
        Assert.Equal(1.0f, selfSim, precision: 3);
    }

    [Fact]
    public void CosineSimilarityAndIoUWorkCorrectly()
    {
        float[] a = SFaceRecognizer.L2Normalize([1f, 0f, 0f]);
        float[] b = SFaceRecognizer.L2Normalize([0f, 1f, 0f]);
        float[] c = SFaceRecognizer.L2Normalize([1f, 1f, 0f]);

        Assert.Equal(0f, SFaceRecognizer.CosineSimilarity(a, b), precision: 4);
        Assert.Equal(MathF.Sqrt(0.5f), SFaceRecognizer.BestMatchSimilarity(a, [b, c]), precision: 4);

        float iouSame = YuNetDetector.ComputeIoU(new Rect2f(0, 0, 10, 10), new Rect2f(0, 0, 10, 10));
        float iouDisjoint = YuNetDetector.ComputeIoU(new Rect2f(0, 0, 10, 10), new Rect2f(20, 20, 10, 10));
        Assert.Equal(1f, iouSame, precision: 4);
        Assert.Equal(0f, iouDisjoint, precision: 4);
    }
}
