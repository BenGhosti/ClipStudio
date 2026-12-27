using ClipStudio.App.Controls;
using ClipStudio.Core;

namespace ClipStudio.App;

/// <summary>Batch category/tags/visibility editor for multiple selected library clips.</summary>
internal sealed class BatchOrganizeClipDialog : Form
{
    private readonly TextBox _categoryBox, _tagsBox;
    private readonly DropdownBox _categoryModeBox, _tagsModeBox, _visibilityBox;
    private readonly FlatButton _saveButton, _cancelButton;

    public int CategoryMode => _categoryModeBox.SelectedIndex; // 0 keep, 1 set, 2 clear
    public int TagsMode => _tagsModeBox.SelectedIndex; // 0 add, 1 replace, 2 remove, 3 clear
    public int VisibilityMode => _visibilityBox.SelectedIndex; // 0 keep, 1 hide, 2 show
    public string Category => ClipOrganization.NormalizeCategory(_categoryBox.Text);
    public string Tags => ClipOrganization.NormalizeTags(_tagsBox.Text);
    public bool ChangesCategory => CategoryMode != 0;
    public bool ChangesTags => TagsMode != 0;
    public bool ChangesVisibility => VisibilityMode != 0;
    public bool HiddenValue => VisibilityMode == 1;

    public BatchOrganizeClipDialog(MainForm host, int count, IReadOnlyList<string>? knownCategories = null, IReadOnlyList<string>? knownTags = null)
    {
        AutoScaleMode = AutoScaleMode.None;
        Text = $"Organize {count} clip(s)";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.FontBase;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        KeyPreview = true;
        ClientSize = new Size(Theme.S(this, 520), Theme.S(this, 430));
        try { Icon = host.Icon; } catch { /* ignore */ }
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

        var title = new Label
        {
            Text = $"Apply to {count} selected clip(s)", BackColor = Theme.Bg, ForeColor = Theme.Text, Font = Theme.FontTitle,
            AutoSize = false, UseMnemonic = false
        };
        var catLabel = MakeLabel("Category");
        _categoryModeBox = new DropdownBox { BackColor = Theme.Card };
        _categoryModeBox.SetItems(["Keep category unchanged", "Set category to…", "Clear category"], 0);
        _categoryBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase,
            PlaceholderText = "e.g. Valorant, Funny moments, Montage", MaxLength = ClipOrganization.MaxCategoryLength, Enabled = false
        };
        var catHint = MakeHint(knownCategories is { Count: > 0 }
            ? "Existing: " + string.Join(" · ", knownCategories.Take(5))
            : "Choose “Set category to…” to assign a category.");
        var tagsLabel = MakeLabel("Tags");
        _tagsModeBox = new DropdownBox { BackColor = Theme.Card };
        _tagsModeBox.SetItems(["Add tags (keep existing)", "Replace all tags", "Remove these tags", "Clear all tags"], 0);
        _tagsBox = new TextBox
        {
            BackColor = Theme.Input, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontBase,
            PlaceholderText = "comma-separated, e.g. clutch, ranked, friends", MaxLength = 400, Enabled = true
        };
        var tagHint = MakeHint(knownTags is { Count: > 0 }
            ? "Existing: " + string.Join(" · ", knownTags.Take(8))
            : "New tags are created automatically.");
        var visLabel = MakeLabel("Visibility");
        _visibilityBox = new DropdownBox { BackColor = Theme.Card };
        _visibilityBox.SetItems(["Keep visibility unchanged", "Hide from library (invisible)", "Show in library (visible)"], 0);
        var visHint = MakeHint("Hidden clips disappear from the normal gallery; use Library → Visibility → “Hidden clips” to see them.");

        _saveButton = new FlatButton { Text = $"Apply to {count}", Icon = AppIcon.Check, IconSize = 13, Style = ButtonStyle.Primary, AccentOverride = Theme.Accent, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _saveButton.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        _cancelButton = new FlatButton { Text = "Cancel", Style = ButtonStyle.Dark, Radius = 9, BackColor = Theme.Bg, Font = Theme.FontButtonSmall };
        _cancelButton.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };

        Controls.AddRange([title, catLabel, _categoryModeBox, _categoryBox, catHint, tagsLabel, _tagsModeBox, _tagsBox, tagHint,
            visLabel, _visibilityBox, visHint, _saveButton, _cancelButton]);

        _categoryModeBox.SelectedIndexChanged += (_, _) =>
        {
            _categoryBox.Enabled = _categoryModeBox.SelectedIndex == 1;
            if (_categoryBox.Enabled) _categoryBox.Focus();
        };
        _tagsModeBox.SelectedIndexChanged += (_, _) =>
        {
            _tagsBox.Enabled = _tagsModeBox.SelectedIndex != 3;
            if (_tagsBox.Enabled) _tagsBox.Focus();
        };

        void Place()
        {
            int pad = Theme.S(this, 18);
            int w = ClientSize.Width - pad * 2;
            int y = Theme.S(this, 14);
            title.Bounds = new Rectangle(pad, y, w, Theme.S(this, 30)); y += Theme.S(this, 38);
            catLabel.Bounds = new Rectangle(pad, y, w, Theme.S(this, 18)); y += Theme.S(this, 20);
            _categoryModeBox.Bounds = new Rectangle(pad, y, w, Theme.S(this, 28)); y += Theme.S(this, 34);
            _categoryBox.Bounds = new Rectangle(pad, y, w, Theme.S(this, 28)); y += Theme.S(this, 32);
            catHint.Bounds = new Rectangle(pad, y, w, Theme.S(this, 16)); y += Theme.S(this, 26);
            tagsLabel.Bounds = new Rectangle(pad, y, w, Theme.S(this, 18)); y += Theme.S(this, 20);
            _tagsModeBox.Bounds = new Rectangle(pad, y, w, Theme.S(this, 28)); y += Theme.S(this, 34);
            _tagsBox.Bounds = new Rectangle(pad, y, w, Theme.S(this, 28)); y += Theme.S(this, 32);
            tagHint.Bounds = new Rectangle(pad, y, w, Theme.S(this, 16)); y += Theme.S(this, 26);
            visLabel.Bounds = new Rectangle(pad, y, w, Theme.S(this, 18)); y += Theme.S(this, 20);
            _visibilityBox.Bounds = new Rectangle(pad, y, w, Theme.S(this, 28)); y += Theme.S(this, 32);
            visHint.Bounds = new Rectangle(pad, y, w, Theme.S(this, 30));
            int by = ClientSize.Height - Theme.S(this, 16) - Theme.S(this, 34);
            _saveButton.Bounds = new Rectangle(ClientSize.Width - pad - Theme.S(this, 136), by, Theme.S(this, 136), Theme.S(this, 34));
            _cancelButton.Bounds = new Rectangle(_saveButton.Left - Theme.S(this, 8) - Theme.S(this, 100), by, Theme.S(this, 100), Theme.S(this, 34));
        }
        Layout += (_, _) => Place();
        Place();
        Shown += (_, _) => _categoryModeBox.Focus();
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
