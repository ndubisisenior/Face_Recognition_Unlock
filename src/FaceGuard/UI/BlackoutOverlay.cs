using FaceGuard.Services;

namespace FaceGuard.UI;

/// <summary>
/// Full-screen black, top-most windows covering every monitor while the owner is away.
/// This is a privacy screen, not a security boundary: FaceGuard escalates to a real Windows lock
/// when an intruder or keyboard/mouse activity is detected, or when the blackout lasts too long.
/// </summary>
internal sealed class BlackoutOverlay : IDisposable
{
    private readonly List<Form> _forms = [];
    private bool _cursorHidden;

    public bool IsActive => _forms.Count > 0;

    /// <summary>Environment.TickCount (as uint) when the blackout began; used to ignore earlier input.</summary>
    public uint ShownAtTick { get; private set; }

    public void Show(bool turnDisplayOff)
    {
        if (IsActive)
        {
            return;
        }

        foreach (Screen screen in Screen.AllScreens)
        {
            var form = new Form
            {
                FormBorderStyle = FormBorderStyle.None,
                BackColor = Color.Black,
                StartPosition = FormStartPosition.Manual,
                Bounds = screen.Bounds,
                TopMost = true,
                ShowInTaskbar = false,
                ControlBox = false,
                Text = "FaceGuard Blackout"
            };
            // Swallow Alt+F4 so the cover can't simply be closed.
            form.FormClosing += (_, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                }
            };
            _forms.Add(form);
            form.Show();
        }

        _forms[0].Activate();

        if (!_cursorHidden)
        {
            Cursor.Hide();
            _cursorHidden = true;
        }

        ShownAtTick = unchecked((uint)Environment.TickCount);
        DisplayPower.KeepSystemAwake(true);

        if (turnDisplayOff)
        {
            DisplayPower.TurnMonitorOff(_forms[0].Handle);
        }
    }

    public void Hide(bool wakeDisplay)
    {
        if (!IsActive)
        {
            return;
        }

        foreach (Form form in _forms)
        {
            form.Hide();
            form.Dispose();
        }
        _forms.Clear();

        if (_cursorHidden)
        {
            Cursor.Show();
            _cursorHidden = false;
        }

        DisplayPower.KeepSystemAwake(false);

        if (wakeDisplay)
        {
            DisplayPower.WakeMonitor();
        }
    }

    /// <summary>True if keyboard/mouse input happened after the blackout started (ignoring the first <paramref name="ignoreFirstMs"/>).</summary>
    public bool HasInputSinceShown(uint ignoreFirstMs)
    {
        if (!IsActive || !DisplayPower.TryGetLastInputTick(out uint lastInput))
        {
            return false;
        }

        uint sinceShown = unchecked(lastInput - ShownAtTick);
        // Input from before the blackout wraps to a huge value; treat anything past int.MaxValue as "before".
        return sinceShown > ignoreFirstMs && sinceShown < int.MaxValue;
    }

    public void Dispose() => Hide(wakeDisplay: false);
}
