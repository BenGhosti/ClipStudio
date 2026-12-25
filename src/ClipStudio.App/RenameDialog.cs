using ClipStudio.App.Controls;

namespace ClipStudio.App;

internal sealed class RenameDialog : Form
{
    private readonly TextBox _box;

    public string NewTitle => _box.Text.Trim();

    public RenameDialog(string currentTitle)
    {
        AutoScaleMode = AutoScaleMode.None;
        Text = "Clip umbenennen";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(Theme.S(this, 480), Theme.S(this, 150));

        var label = new Label { Text = "Neuer Titel (wird als MKV-Tag gespeichert, Datei wird umbenannt):", Font = Theme.FontSmall, ForeColor = Theme.TextMuted, BackColor = Theme.Bg, Bounds = new Rectangle(Theme.S(this, 16), Theme.S(this, 14), Theme.S(this, 448), Theme.S(this, 20)) };
        Controls.Add(label);
        _box = new TextBox { Text = currentTitle, BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase, Bounds = new Rectangle(Theme.S(this, 16), Theme.S(this, 40), Theme.S(this, 448), Theme.S(this, 28)) };
        _box.SelectAll();
        Controls.Add(_box);
        var ok = new FlatButton { Text = "Übernehmen", Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButton, Bounds = new Rectangle(Theme.S(this, 328), Theme.S(this, 92), Theme.S(this, 136), Theme.S(this, 38)) };
        ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        Controls.Add(ok);
        var cancel = new FlatButton { Text = "Abbrechen", Style = ButtonStyle.Ghost, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButton, Bounds = new Rectangle(Theme.S(this, 220), Theme.S(this, 92), Theme.S(this, 100), Theme.S(this, 38)) };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(cancel);
        AcceptButton = null;
        KeyPreview = true;
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { DialogResult = DialogResult.OK; Close(); }
            else if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); }
        };
    }
}
