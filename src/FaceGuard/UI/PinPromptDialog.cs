namespace FaceGuard.UI;

public sealed class PinPromptDialog : Form
{
    private readonly TextBox _pinBox;
    private readonly TextBox? _confirmBox;
    private readonly Label _errorLabel;
    private readonly Func<string, bool>? _validator;

    private PinPromptDialog(
        string title,
        string prompt,
        bool confirmMode,
        Func<string, bool>? validator)
    {
        _validator = validator;

        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(360, confirmMode ? 235 : 175);
        BackColor = Color.FromArgb(24, 28, 36);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);

        var promptLabel = new Label
        {
            Text = prompt,
            Location = new Point(20, 16),
            Size = new Size(320, 24),
            ForeColor = Color.Gainsboro
        };

        _pinBox = new TextBox
        {
            Location = new Point(20, 46),
            Size = new Size(320, 28),
            UseSystemPasswordChar = true,
            BackColor = Color.FromArgb(36, 42, 54),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };

        int nextTop = 82;
        if (confirmMode)
        {
            var confirmLabel = new Label
            {
                Text = "Confirm PIN:",
                Location = new Point(20, nextTop),
                Size = new Size(320, 22),
                ForeColor = Color.Gainsboro
            };
            Controls.Add(confirmLabel);

            _confirmBox = new TextBox
            {
                Location = new Point(20, nextTop + 26),
                Size = new Size(320, 28),
                UseSystemPasswordChar = true,
                BackColor = Color.FromArgb(36, 42, 54),
                ForeColor = Color.White,
                BorderStyle = BorderStyle.FixedSingle
            };
            Controls.Add(_confirmBox);
            nextTop += 62;
        }

        _errorLabel = new Label
        {
            Text = string.Empty,
            Location = new Point(20, nextTop),
            Size = new Size(320, 22),
            ForeColor = Color.FromArgb(248, 113, 113)
        };

        var okButton = new Button
        {
            Text = "OK",
            Location = new Point(172, nextTop + 32),
            Size = new Size(80, 32),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(37, 99, 235),
            ForeColor = Color.White
        };
        okButton.FlatAppearance.BorderSize = 0;
        okButton.Click += OnOkClick;

        var cancelButton = new Button
        {
            Text = "Cancel",
            DialogResult = DialogResult.Cancel,
            Location = new Point(260, nextTop + 32),
            Size = new Size(80, 32),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(55, 65, 81),
            ForeColor = Color.White
        };
        cancelButton.FlatAppearance.BorderSize = 0;

        Controls.AddRange([promptLabel, _pinBox, _errorLabel, okButton, cancelButton]);
        AcceptButton = okButton;
        CancelButton = cancelButton;
    }

    public string EnteredPin => _pinBox.Text;

    public static bool PromptVerify(IWin32Window owner, Func<string, bool> verifier, string actionDescription)
    {
        using var dlg = new PinPromptDialog(
            "Fallback PIN Required",
            $"Enter your FaceGuard PIN to {actionDescription}:",
            confirmMode: false,
            validator: verifier);
        return dlg.ShowDialog(owner) == DialogResult.OK;
    }

    public static string? PromptNewPin(IWin32Window owner)
    {
        using var dlg = new PinPromptDialog(
            "Set Fallback PIN",
            "Enter a new PIN (at least 4 characters):",
            confirmMode: true,
            validator: null);
        return dlg.ShowDialog(owner) == DialogResult.OK ? dlg.EnteredPin : null;
    }

    private void OnOkClick(object? sender, EventArgs e)
    {
        string pin = _pinBox.Text;
        if (_confirmBox is not null)
        {
            if (pin.Length < 4)
            {
                _errorLabel.Text = "PIN must be at least 4 characters.";
                return;
            }
            if (!string.Equals(pin, _confirmBox.Text, StringComparison.Ordinal))
            {
                _errorLabel.Text = "PIN entries do not match.";
                return;
            }
        }
        else if (_validator is not null && !_validator(pin))
        {
            _errorLabel.Text = "Incorrect PIN.";
            _pinBox.SelectAll();
            _pinBox.Focus();
            return;
        }

        DialogResult = DialogResult.OK;
        Close();
    }
}
