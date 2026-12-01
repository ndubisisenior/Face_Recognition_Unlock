using FaceGuard.Models;
using FaceGuard.Services;
using Xunit;

namespace FaceGuard.Tests;

public class PinAndSettingsTests
{
    [Fact]
    public void PinHashAndVerifyRoundTrip()
    {
        (string hash, string salt) = PinHelper.CreatePinHash("4829");
        Assert.True(PinHelper.VerifyPin("4829", hash, salt));
        Assert.False(PinHelper.VerifyPin("0000", hash, salt));
        Assert.False(PinHelper.VerifyPin("", hash, salt));
    }

    [Fact]
    public void ShortPinThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => PinHelper.CreatePinHash("123"));
    }

    [Fact]
    public void SettingsStoreSavesAndLoadsEmbeddingsAndPin()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "FaceGuardTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            string path = Path.Combine(tempDir, "settings.json");
            var store = new SettingsStore(path);

            (string hash, string salt) = PinHelper.CreatePinHash("9876");
            var settings = new AppSettings
            {
                AbsenceTimeoutSeconds = 20,
                RecognitionThreshold = 0.45f,
                EnrolledName = "Alice",
                EnrolledEmbeddings = [[0.1f, 0.2f, 0.3f]],
                PinHashBase64 = hash,
                PinSaltBase64 = salt
            };

            store.Save(settings);
            AppSettings reloaded = store.Load();

            Assert.Equal(20, reloaded.AbsenceTimeoutSeconds);
            Assert.Equal(0.45f, reloaded.RecognitionThreshold, precision: 3);
            Assert.Equal("Alice", reloaded.EnrolledName);
            Assert.Single(reloaded.EnrolledEmbeddings);
            Assert.True(reloaded.HasPinConfigured);
            Assert.True(PinHelper.VerifyPin("9876", reloaded.PinHashBase64, reloaded.PinSaltBase64));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
