using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace FaceGuard.Vision;

/// <summary>
/// Runs OpenCV Zoo's YuNet (2023mar) ONNX model via ONNX Runtime to detect faces and 5 landmarks.
/// </summary>
public sealed class YuNetDetector : IDisposable
{
    private const int InputWidth = 640;
    private const int InputHeight = 640;
    private static readonly int[] Strides = [8, 16, 32];

    private readonly InferenceSession _session;
    private readonly float[] _inputBuffer = new float[3 * InputHeight * InputWidth];

    public YuNetDetector(string modelPath)
    {
        if (!File.Exists(modelPath))
        {
            throw new FileNotFoundException("YuNet ONNX model not found.", modelPath);
        }

        var options = new SessionOptions
        {
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        _session = new InferenceSession(modelPath, options);
    }

    public List<FaceDetection> Detect(Mat bgrFrame, float scoreThreshold = 0.70f, float nmsThreshold = 0.30f, int topK = 5)
    {
        if (bgrFrame.Empty())
        {
            return [];
        }

        float scale = Math.Min((float)InputWidth / bgrFrame.Width, (float)InputHeight / bgrFrame.Height);
        int resizedW = Math.Max(1, (int)MathF.Round(bgrFrame.Width * scale));
        int resizedH = Math.Max(1, (int)MathF.Round(bgrFrame.Height * scale));

        using var resized = new Mat();
        Cv2.Resize(bgrFrame, resized, new OpenCvSharp.Size(resizedW, resizedH), 0, 0, InterpolationFlags.Linear);

        using var padded = new Mat(InputHeight, InputWidth, MatType.CV_8UC3, Scalar.Black);
        using (var roi = new Mat(padded, new Rect(0, 0, resizedW, resizedH)))
        {
            resized.CopyTo(roi);
        }

        MatTensorHelper.FillNchwBgrFloatBuffer(padded, _inputBuffer);

        var inputTensor = new DenseTensor<float>(_inputBuffer, [1, 3, InputHeight, InputWidth]);
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input", inputTensor)
        };

        using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = _session.Run(inputs);
        var byName = results.ToDictionary(r => r.Name, r => r.AsTensor<float>());

        var candidates = new List<FaceDetection>();
        foreach (int stride in Strides)
        {
            Tensor<float> cls = byName[$"cls_{stride}"];
            Tensor<float> obj = byName[$"obj_{stride}"];
            Tensor<float> bbox = byName[$"bbox_{stride}"];
            Tensor<float> kps = byName[$"kps_{stride}"];

            int cols = InputWidth / stride;
            int rows = InputHeight / stride;

            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int idx = r * cols + c;
                    float clsScore = Math.Clamp(cls[0, idx, 0], 0f, 1f);
                    float objScore = Math.Clamp(obj[0, idx, 0], 0f, 1f);
                    float score = MathF.Sqrt(clsScore * objScore);

                    if (score < scoreThreshold)
                    {
                        continue;
                    }

                    float cx = (c + bbox[0, idx, 0]) * stride;
                    float cy = (r + bbox[0, idx, 1]) * stride;
                    float w = MathF.Exp(bbox[0, idx, 2]) * stride;
                    float h = MathF.Exp(bbox[0, idx, 3]) * stride;

                    float x1 = Math.Clamp((cx - 0.5f * w) / scale, 0f, bgrFrame.Width);
                    float y1 = Math.Clamp((cy - 0.5f * h) / scale, 0f, bgrFrame.Height);
                    float bw = Math.Clamp(w / scale, 0f, bgrFrame.Width - x1);
                    float bh = Math.Clamp(h / scale, 0f, bgrFrame.Height - y1);

                    var landmarks = new Point2f[5];
                    for (int k = 0; k < 5; k++)
                    {
                        float lx = (c + kps[0, idx, k * 2]) * stride / scale;
                        float ly = (r + kps[0, idx, k * 2 + 1]) * stride / scale;
                        landmarks[k] = new Point2f(lx, ly);
                    }

                    candidates.Add(new FaceDetection(new Rect2f(x1, y1, bw, bh), score, landmarks));
                }
            }
        }

        return ApplyNms(candidates, nmsThreshold, topK);
    }

    private static List<FaceDetection> ApplyNms(List<FaceDetection> detections, float iouThreshold, int topK)
    {
        if (detections.Count == 0)
        {
            return [];
        }

        detections.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));
        var kept = new List<FaceDetection>(Math.Min(topK, detections.Count));

        foreach (FaceDetection candidate in detections)
        {
            bool suppressed = false;
            foreach (FaceDetection selected in kept)
            {
                if (ComputeIoU(candidate.BoundingBox, selected.BoundingBox) >= iouThreshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
            {
                kept.Add(candidate);
                if (kept.Count >= topK)
                {
                    break;
                }
            }
        }

        return kept;
    }

    public static float ComputeIoU(Rect2f a, Rect2f b)
    {
        float x1 = Math.Max(a.X, b.X);
        float y1 = Math.Max(a.Y, b.Y);
        float x2 = Math.Min(a.X + a.Width, b.X + b.Width);
        float y2 = Math.Min(a.Y + a.Height, b.Y + b.Height);

        float interW = Math.Max(0f, x2 - x1);
        float interH = Math.Max(0f, y2 - y1);
        float interArea = interW * interH;
        float unionArea = a.Width * a.Height + b.Width * b.Height - interArea;

        return unionArea > 0f ? interArea / unionArea : 0f;
    }

    public void Dispose() => _session.Dispose();
}
