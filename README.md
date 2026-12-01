# FaceGuard — Facial Recognition Auto-Lock & Windows Hello Companion

FaceGuard monitors your webcam for your enrolled face and automatically locks Windows if your face is not recognized for **15 seconds** (configurable). When Windows locks, FaceGuard immediately releases the webcam so **Windows Hello Face** (or your Windows PIN/password) can unlock your PC seamlessly, then resumes monitoring as soon as you sign back in.

## Features

- **Enrolled-Face Verification (YuNet + SFace ONNX)**: Detects faces with OpenCV Zoo's YuNet (`face_detection_yunet_2023mar.onnx`) and verifies identity against your enrolled 5-sample 128-D SFace embeddings (`face_recognition_sface_2021dec.onnx`). Unrecognized faces do **not** reset the absence timer.
- **15-Second Absence Auto-Lock**: Calls `user32.dll!LockWorkStation()` when your enrolled face is absent for 15 seconds (adjustable 5–300s).
- **Windows Hello Friendly**: Subscribes to `SystemEvents.SessionSwitch` to release the webcam on `SessionLock` (preventing camera conflicts on the lock screen) and automatically restarts monitoring with a fresh timer on `SessionUnlock`.
- **Blackout Mode (default on)**: Instead of locking right away, FaceGuard covers every screen in black, turns the display off and **keeps the camera watching**. When your enrolled face comes back (2 consecutive matches) the screen turns back on instantly — no sign-in needed. The blackout escalates to a real Windows lock when:
  - an **unrecognized face** stays in view for 2 seconds (an intruder photo is taken),
  - the **keyboard or mouse** is used and your face isn't verified within 3 seconds,
  - the camera becomes unavailable, or
  - the blackout lasts longer than the configured maximum (10 minutes by default).
- **Telegram Intruder Alerts**: The intruder photo is saved to `%LocalAppData%\FaceGuard\Intruders\` and sent to your Telegram via your own bot (retried if offline).
- **Fallback PIN Protection**: Optional PBKDF2-SHA256 fallback PIN protects pausing monitoring, clearing your face profile, or exiting the tray app.
- **System Tray & Auto-Start**: Minimizes to the Windows system tray and supports optional sign-in startup.

## Build & Run

Requires **.NET 8 SDK** (`dotnet` 8.0+) on Windows x64:

```powershell
# Build
dotnet build FaceGuard.sln

# Run unit tests
dotnet test FaceGuard.sln

# Launch FaceGuard
dotnet run --project src/FaceGuard/FaceGuard.csproj
```

## First-Time Setup

1. Launch **FaceGuard** and click **Enroll Face (5 Samples)** while looking at your webcam (slightly turn your head across the 5 captures for reliable matching).
2. *(Optional)* Click **Set / Change PIN** to add a fallback PIN that protects pausing or exiting FaceGuard.
3. *(Optional)* **Telegram alerts** — Telegram bots can't message a phone number directly, so:
   1. In Telegram, message **@BotFather**, send `/newbot`, and copy the bot token it gives you.
   2. Open your new bot and press **Start** (or send it any message).
   3. In FaceGuard, paste the token, click **Detect Chat ID**, then **Send Test Message**, and tick **Send intruder photo to Telegram**.
4. Make sure **Windows Hello Face** (or your Windows PIN) is enabled in **Windows Settings → Accounts → Sign-in options** so Windows unlocks automatically when you sit back down.
