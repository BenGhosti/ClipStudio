using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Small dialog to assign a category, comma-separated tags and the hidden flag to a clip.</summary>
internal sealed class OrganizeClipDialog : Form
{
    private readonly TextBox _categoryBox, _tagsBox;
    private readonly ToggleSwitch _hiddenToggle;
    private readonly FlatButton _saveButton, _cancelButton;

    public string Category => ClipOrganization.NormalizeCategory(_categoryBox.Text);
    public string Tags => ClipOrganization.NormalizeTags(_tagsBox.Text);
    public bool Hidden => _hiddenToggle.Checked;

    public OrganizeClipDialog(MainForm host, LibraryClip clip, IReadOnlyList<string>? knownCategories = null, IReadOnlyList<string>? knownTags = null)
    {
        AutoScaleMode = AutoScaleMode.None;
        Text = "Organize clip – tags & visibility";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(Theme.S(this, 480), Theme.S(this, 336));
        try { Icon = host.Icon; } catch { /* ignore */ }
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

        var title = new Label
        {
            Text = ClipTitles.DisplayTitle(clip), BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.FontTitle,
            AutoEllipsis = true, UseMnemonic = false
        };
        Controls.Add(title);

        var categoryLabel = MakeLabel("Category");
        Controls.Add(categoryLabel);
        _categoryBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase,
            PlaceholderText = "e.g. Valorant, Funny moments, Montage", MaxLength = ClipOrganization.MaxCategoryLength,
            Text = clip.Category ?? string.Empty
        };
        Controls.Add(_categoryBox);
        var categoryHint = MakeHint(knownCategories is { Count: > 0 }
            ? "Existing: " + string.Join(" · ", knownCategories.Take(5))
            : "Groups clips in the Library → Category filter.");
        Controls.Add(categoryHint);

        var tagsLabel = MakeLabel("Tags");
        Controls.Add(tagsLabel);
        _tagsBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase,
            PlaceholderText = "comma-separated, e.g. clutch, ranked, friends", MaxLength = 400,
            Text = clip.Tags ?? string.Empty
        };
        Controls.Add(_tagsBox);
        var tagsHint = MakeHint(knownTags is { Count: > 0 }
            ? "New tags are created automatically. Existing: " + string.Join(" · ", knownTags.Take(7))
            : "Type tags separated by commas – new tags are created automatically.");
        Controls.Add(tagsHint);

        _hiddenToggle = new ToggleSwitch { BackColor = Theme.Bg, Checked = clip.Hidden };
        Controls.Add(_hiddenToggle);
        var hiddenLabel = new Label
        {
            Text = "Hide clip (invisible in library)", BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.FontLabel,
            AutoSize = false, UseMnemonic = false
        };
        Controls.Add(hiddenLabel);
        var hiddenHint = MakeHint("Hidden clips stay out of the normal gallery – switch Library → Visibility to “Hidden clips” to see them.");
        Controls.Add(hiddenHint);

        _saveButton = new FlatButton { Text = "Save", Icon = AppIcon.Check, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _saveButton.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        _cancelButton = new FlatButton { Text = "Cancel", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _cancelButton.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(_saveButton);
        Controls.Add(_cancelButton);
        KeyPreview = true;

        void Place()
        {
            int pad = Theme.S(this, 18);
            int w = ClientSize.Width - pad * 2;
            int y = Theme.S(this, 14);
            title.Bounds = new Rectangle(pad, y, w, Theme.S(this, 30)); y += Theme.S(this, 40);
            categoryLabel.Bounds = new Rectangle(pad, y, w, Theme.S(this, 18)); y += Theme.S(this, 20);
            _categoryBox.Bounds = new Rectangle(pad, y, w, Theme.S(this, 30)); y += Theme.S(this, 34);
            categoryHint.Bounds = new Rectangle(pad, y, w, Theme.S(this, 18)); y += Theme.S(this, 28);
            tagsLabel.Bounds = new Rectangle(pad, y, w, Theme.S(this, 18)); y += Theme.S(this, 20);
            _tagsBox.Bounds = new Rectangle(pad, y, w, Theme.S(this, 30)); y += Theme.S(this, 34);
            tagsHint.Bounds = new Rectangle(pad, y, w, Theme.S(this, 18)); y += Theme.S(this, 28);
            _hiddenToggle.Bounds = new Rectangle(pad, y, Theme.S(this, 36), Theme.S(this, 20));
            hiddenLabel.Bounds = new Rectangle(pad + Theme.S(this, 48), y - Theme.S(this, 2), w - Theme.S(this, 48), Theme.S(this, 24));
            hiddenHint.Bounds = new Rectangle(pad, y + Theme.S(this, 26), w - Theme.S(this, 140), Theme.S(this, 32));
            int by = ClientSize.Height - Theme.S(this, 16) - Theme.S(this, 34);
            _saveButton.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(this, 104), by, Theme.S(this, 104), Theme.S(this, 34));
            _cancelButton.Bounds = new Rectangle(_saveButton.Left - Theme.S(this, 8) - Theme.S(this, 100), by, Theme.S(this, 100), Theme.S(this, 34));
        }
        Layout += (_, _) => Place();
        Place();
        Shown += (_, _) => { _categoryBox.Focus(); _categoryBox.SelectAll(); };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            DialogResult = DialogResult.Cancel;
            Close();
        }
        else if (e.KeyCode == Keys.Enter)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            DialogResult = DialogResult.OK;
            Close();
        }
    }

    private Label MakeLabel(string text) => new()
    {
        Text = text, BackColor = Theme.Bg, ForeColor = Theme.TextMuted, Font = Theme.FontSmall,
        AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft
    };

    private Label MakeHint(string text) => new()
    {
        Text = text, BackColor = Theme.Bg, ForeColor = Theme.TextDim, Font = Theme.FontTiny,
        AutoSize = false, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft
    };
}
