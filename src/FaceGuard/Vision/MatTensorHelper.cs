using OpenCvSharp;

namespace FaceGuard.Vision;

internal static class MatTensorHelper
{
    public static unsafe void FillNchwBgrFloatBuffer(Mat bgrMat, float[] destination)
    {
        if (bgrMat.Channels() != 3)
        {
            throw new ArgumentException("Expected a 3-channel BGR image.", nameof(bgrMat));
        }

        int height = bgrMat.Rows;
        int width = bgrMat.Cols;
        int channelSize = height * width;
        long step = bgrMat.Step();
        byte* basePtr = (byte*)bgrMat.DataPointer;

        for (int y = 0; y < height; y++)
        {
            byte* row = basePtr + y * step;
            int rowOffset = y * width;
            for (int x = 0; x < width; x++)
            {
                int px = x * 3;
                int dstIdx = rowOffset + x;
                destination[dstIdx] = row[px];
                destination[channelSize + dstIdx] = row[px + 1];
                destination[2 * channelSize + dstIdx] = row[px + 2];
            }
        }
    }
}
