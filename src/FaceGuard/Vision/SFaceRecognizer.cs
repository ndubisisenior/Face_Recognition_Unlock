using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace FaceGuard.Vision;

/// <summary>
/// Runs OpenCV Zoo's SFace (2021dec) ONNX model via ONNX Runtime to extract
/// 128-dimensional L2-normalized face embeddings and compute cosine similarity.
/// </summary>
public sealed class SFaceRecognizer : IDisposable
{
    private const int AlignedSize = 112;
    private static readonly Point2f[] ReferenceLandmarks =
    [
        new(38.2946f, 51.6963f),
        new(73.5318f, 51.5014f),
        new(56.0252f, 71.7366f),
        new(41.5493f, 92.3655f),
        new(70.7299f, 92.2041f)
    ];

    private readonly InferenceSession _session;
    private readonly float[] _inputBuffer = new float[3 * AlignedSize * AlignedSize];

    public SFaceRecognizer(string modelPath)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("SFace ONNX model not found.", modelPath);
        }

        var options = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        _session = new InferenceSession(modelPath, options);
    }

    /// <summary>
    /// Aligns the detected face to the 112x112 canonical template and extracts its normalized embedding.
    /// </summary>
    public float[] ExtractEmbedding(Mat bgrFrame, FaceDetection detection)
    {
        using Mat aligned = AlignFace(bgrFrame, detection.Landmarks);
        return ExtractEmbeddingFromAligned(aligned);
    }

    internal float[] ExtractEmbeddingFromAligned(Mat aligned112Bgr)
    {
        MatTensorHelper.FillNchwBgrFloatBuffer(aligned112Bgr, _inputBuffer);

        var tensor = new DenseTensor<float>(_inputBuffer, [1, 3, AlignedSize, AlignedSize]);
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("data", tensor)
        };

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = _session.Run(inputs);
        Tensor<float> output = results.First().AsTensor<float>();

        float[] embedding = new float[output.Length];
        for (int i = 0; i < embedding.Length; i++)
        {
            embedding[i] = output.GetValue(i);
        }

        return L2Normalize(embedding);
    }

    public static Mat AlignFace(Mat bgrFrame, Point2f[] landmarks)
    {
        if (landmarks.Length != 5)
        {
            throw new ArgumentException("Exactly 5 facial landmarks are required for alignment.", nameof(landmarks));
        }

        using var srcMat = InputArray.Create(landmarks);
        using var dstMat = InputArray.Create(ReferenceLandmarks);
        using Mat? transform = Cv2.EstimateAffinePartial2D(srcMat, dstMat);

        var aligned = new Mat();
        if (transform is null || transform.Empty())
        {
            Cv2.Resize(bgrFrame, aligned, new OpenCvSharp.Size(AlignedSize, AlignedSize));
            return aligned;
        }

        Cv2.WarpAffine(
            bgrFrame,
            aligned,
            transform,
            new OpenCvSharp.Size(AlignedSize, AlignedSize),
            InterpolationFlags.Cubic,
            BorderTypes.Constant,
            Scalar.Black);

        return aligned;
    }

    public static float[] L2Normalize(float[] vector)
    {
        double sumSq = 0;
        for (int i = 0; i < vector.Length; i++)
        {
            sumSq += (double)vector[i] * vector[i];
        }

        float norm = (float)Math.Sqrt(sumSq);
        if (norm <= 1e-12f)
        {
            return vector;
        }

        float[] normalized = new float[vector.Length];
        for (int i = 0; i < vector.Length; i++)
        {
            normalized[i] = vector[i] / norm;
        }
        return normalized;
    }

    public static float CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length || a.Length == 0)
        {
            return 0f;
        }

        double dot = 0;
        double normA = 0;
        double normB = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            normA += (double)a[i] * a[i];
            normB += (double)b[i] * b[i];
        }

        double denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom > 1e-12 ? (float)(dot / denom) : 0f;
    }

    public static float BestMatchSimilarity(ReadOnlySpan<float> candidate, IReadOnlyList<float[]> enrolledEmbeddings)
    {
        float best = -1f;
        foreach (float[] enrolled in enrolledEmbeddings)
        {
            float score = CosineSimilarity(candidate, enrolled);
            if (score > best)
            {
                best = score;
            }
        }
        return best;
    }

    public void Dispose() => _session.Dispose();
}
