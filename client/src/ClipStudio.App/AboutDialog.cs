using System.Diagnostics;
using System.Reflection;
using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>About dialog: product info, brand credit (Ben_Ghosti / Instagram) and the full license text.</summary>
internal sealed class AboutDialog : Form
{
    private readonly PictureBox _logo;
    private readonly Label _title, _version, _credit, _copyright;
    private readonly LinkLabel _instagram;
    private readonly TextBox _license;
    private readonly FlatButton _closeButton;

    public AboutDialog()
    {
        AutoScaleMode = AutoScaleMode.None;
        Text = "ClipStudio – About & license";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(Theme.S(this, 700), Theme.S(this, 560));

        var version = Assembly.GetExecutingAssembly().GetName().Version;
        string versionText = version != null ? $"{version.Major}.{version.Minor}.{version.Build}" : "2.2.0";

        _logo = new PictureBox { BackColor = Color.White, SizeMode = PictureBoxSizeMode.Zoom };
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ClipStudio.App.Assets.brand-logo.png");
            if (stream != null) using (var img = Image.FromStream(stream)) _logo.Image = new Bitmap(img);
        }
        catch { /* logo optional */ }

        _title = new Label { Text = "ClipStudio", Font = Theme.FontBig, ForeColor = Theme.Text, BackColor = Theme.Bg, AutoSize = false };
        _version = new Label { Text = "Version " + versionText, Font = Theme.FontSmall, ForeColor = Theme.TextMuted, BackColor = Theme.Bg };
        _credit = new Label { Text = "by Ben_Ghosti", Font = Theme.FontLabel, ForeColor = Theme.Accent, BackColor = Theme.Bg };
        _copyright = new Label { Text = "© 2026 BenGhosti · All rights reserved", Font = Theme.FontTiny, ForeColor = Theme.TextDim, BackColor = Theme.Bg, TextAlign = ContentAlignment.MiddleRight };
        _instagram = new LinkLabel
        {
            Text = "@ben_ghosti on Instagram", Font = Theme.FontSmall, LinkColor = Theme.Accent, ActiveLinkColor = Theme.AccentHover,
            VisitedLinkColor = Theme.Accent, BackColor = Theme.Bg, AutoSize = true, LinkBehavior = LinkBehavior.HoverUnderline
        };
        _instagram.LinkClicked += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo("https://instagram.com/ben_ghosti") { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warn("Instagram link could not be opened", ex); }
        };

        _license = new TextBox
        {
            Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Card, ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontSmall, WordWrap = true, TabStop = false
        };
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ClipStudio.App.LICENSE.txt");
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                _license.Text = reader.ReadToEnd().Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            }
        }
        catch { _license.Text = "ClipStudio License – Copyright (c) 2026 BenGhosti. All rights reserved."; }
        if (_license.TextLength == 0) _license.Text = "ClipStudio License – Copyright (c) 2026 BenGhosti. All rights reserved.";

        _closeButton = new FlatButton { Text = "Close", Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 10, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _closeButton.Click += (_, _) => Close();

        Controls.AddRange([_logo, _title, _version, _credit, _copyright, _instagram, _license, _closeButton]);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _license.SelectionStart = 0;
        _license.SelectionLength = 0;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_logo is null || _license is null || _closeButton is null || _instagram is null || _copyright is null) return;
        int pad = Theme.S(this, 22);
        _logo.Bounds = new Rectangle(pad, Theme.S(this, 20), Theme.S(this, 78), Theme.S(this, 78));
        _title.Bounds = new Rectangle(pad + Theme.S(this, 94), Theme.S(this, 20), Theme.S(this, 330), Theme.S(this, 30));
        _version.Bounds = new Rectangle(pad + Theme.S(this, 95), Theme.S(this, 50), Theme.S(this, 220), Theme.S(this, 18));
        _credit.Bounds = new Rectangle(pad + Theme.S(this, 95), Theme.S(this, 67), Theme.S(this, 220), Theme.S(this, 18));
        _instagram.Location = new Point(pad + Theme.S(this, 95), Theme.S(this, 85));
        _copyright.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(this, 280), Theme.S(this, 28), Theme.S(this, 280), Theme.S(this, 18));
        _license.Bounds = new Rectangle(pad, Theme.S(this, 124), ClientSize.Width - pad * 2, Theme.S(this, 366));
        _closeButton.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(this, 110), ClientSize.Height - Theme.S(this, 48), Theme.S(this, 110), Theme.S(this, 32));
    }
}
