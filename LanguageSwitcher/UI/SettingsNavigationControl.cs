namespace LanguageSwitcher.UI;

internal sealed record SettingsNavigationPage(
    string Title,
    Control Content,
    string? Description = null,
    string? Symbol = null);

internal sealed class SettingsNavigationControl : UserControl
{
    private const int MinimumNavigationWidth = 164;
    private const int CategoryToggleWidth = 24;
    private const int PageIndent = 28;

    private readonly FlowLayoutPanel _navigationList = new();
    private readonly Panel _navigationPanel = new();
    private readonly Panel _contentHost = new();
    private readonly Dictionary<Control, NavigationPageEntry> _pageEntries = [];
    private readonly List<NavigationCategoryEntry> _categories = [];
    private readonly List<NavigationPageEntry> _pages = [];
    private Font? _categoryFont;
    private NavigationPageEntry? _selectedPage;
    private Control? _currentPage;
    private Control? _runtimeStatus;
    private bool _resizingRows;

    public SettingsNavigationControl()
    {
        Dock = DockStyle.Fill;
        Margin = new Padding(0, UiSpacing.Small, 0, UiSpacing.Small);
        DoubleBuffered = true;

        _navigationPanel.Dock = DockStyle.Left;
        _navigationPanel.Width = MinimumNavigationWidth;
        _navigationPanel.BackColor = UiColors.Sidebar;
        _navigationPanel.Padding = new Padding(
            UiSpacing.Small,
            UiSpacing.Small,
            UiSpacing.Normal,
            0);
        _navigationPanel.Margin = Padding.Empty;

        ConfigureNavigationList();
        RefreshNavigationAppearance();
        _navigationPanel.Controls.Add(_navigationList);

        var separator = new Panel
        {
            Dock = DockStyle.Left,
            Width = 1,
            BackColor = UiColors.Outline,
            Margin = Padding.Empty
        };

        _contentHost.Dock = DockStyle.Fill;
        _contentHost.BackColor = UiColors.Canvas;
        _contentHost.Margin = Padding.Empty;
        Controls.Add(_contentHost);
        Controls.Add(separator);
        Controls.Add(_navigationPanel);
    }

    internal Control? CurrentPageContent => _selectedPage?.Content;

    public void SetRuntimeStatusControl(Control status)
    {
        ArgumentNullException.ThrowIfNull(status);
        _runtimeStatus = status;
        if (_selectedPage is not null)
            _selectedPage.Heading.Controls.Add(status, 1, 0);
    }

    internal IReadOnlyList<string> NavigationHierarchy =>
        _categories
            .Select(category =>
                $"{category.HeaderButton.Text}[" +
                string.Join(
                    ',',
                    category.Pages.Select(page => page.Button.Text)) +
                "]")
            .ToArray();

    internal IReadOnlyList<Button> CategoryButtons =>
        _categories
            .Select(category => category.HeaderButton)
            .ToArray();

    internal IReadOnlyList<Button> PageButtons =>
        _pages
            .Select(page => page.Button)
            .ToArray();

    internal Button? SelectedPageButton =>
        _selectedPage?.Button;

    internal string? SelectedPageTitle =>
        _selectedPage?.Button.Text;

    internal bool CategoriesExpanded =>
        _categories.All(category => category.Expanded);

    internal bool HasExpansionControls =>
        _categories.All(category =>
            ReferenceEquals(
                category.ToggleButton.Parent,
                category.HeaderRow) &&
            category.ToggleButton.Text is "⊟" or "⊞");

    internal bool NavigationScrollbarsEnabled =>
        _navigationList.AutoScroll;

    public void AddCategory(
        string title,
        params SettingsNavigationPage[] pages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(pages);

        _navigationList.SuspendLayout();
        try
        {
            var category = CreateCategory(title);
            _categories.Add(category);
            _navigationList.Controls.Add(category.HeaderRow);

            foreach (var page in pages)
            {
                ArgumentNullException.ThrowIfNull(page);
                var entry = CreatePageEntry(category, page);
                category.Pages.Add(entry);
                _pages.Add(entry);
                _pageEntries.Add(page.Content, entry);
                _navigationList.Controls.Add(entry.Button);
            }

            SetCategoryExpanded(category, expanded: true);
            UpdateNavigationWidth();
            ResizeNavigationRows();
        }
        finally
        {
            _navigationList.ResumeLayout(performLayout: true);
        }
    }

    public void SelectPage(Control content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!_pageEntries.TryGetValue(content, out var page))
        {
            throw new InvalidOperationException(
                "Страница не зарегистрирована в навигации настроек.");
        }

        NavigateTo(page, moveFocus: false);
    }

    public void SetPageTitle(Control content, string title)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (_pageEntries.TryGetValue(content, out var page))
        {
            page.Button.Text = title;
            page.Button.AccessibleName = title;
            UpdateNavigationWidth();
            page.Button.Invalidate();
        }
    }

    internal void ActivateCategory(int categoryIndex)
    {
        if (categoryIndex < 0 ||
            categoryIndex >= _categories.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(categoryIndex));
        }

        var category = _categories[categoryIndex];
        SetCategoryExpanded(category, expanded: true);
        if (category.Pages.FirstOrDefault() is { } firstPage)
        {
            NavigateTo(firstPage, moveFocus: true);
        }
    }

    internal void ProcessNavigationKey(Keys keyCode)
    {
        NavigateByKey(keyCode);
    }

    private void ConfigureNavigationList()
    {
        _navigationList.Dock = DockStyle.Fill;
        _navigationList.Margin = Padding.Empty;
        _navigationList.Padding = Padding.Empty;
        _navigationList.AutoScroll = false;
        _navigationList.BackColor = UiColors.Sidebar;
        _navigationList.FlowDirection = FlowDirection.TopDown;
        _navigationList.WrapContents = false;
        _navigationList.TabIndex = 0;
        _navigationList.AccessibleName = "Разделы настроек";
        // The list can be resized before its child buttons are scaled.
        _navigationList.Layout += (_, _) =>
            ResizeNavigationRows();
    }

    private NavigationCategoryEntry CreateCategory(string title)
    {
        var row = new Panel
        {
            Height = NavigationItemHeight,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        var toggleButton = new CategoryToggleButton
        {
            Dock = DockStyle.Left,
            Width = CategoryToggleWidth,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            FlatStyle = FlatStyle.Flat,
            TextAlign = ContentAlignment.MiddleCenter,
            TabStop = true,
            AccessibleName = $"Свернуть раздел {title}",
            UseVisualStyleBackColor = false
        };
        toggleButton.FlatAppearance.BorderSize = 0;
        ConfigureUnselectedButton(toggleButton);
        toggleButton.FlatAppearance.MouseOverBackColor =
            UiColors.InformationSurface;
        toggleButton.FlatAppearance.MouseDownBackColor =
            UiColors.InformationSurface;

        var headerButton = new Button
        {
            Dock = DockStyle.Fill,
            Text = title,
            Font = _categoryFont ?? Font,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            FlatStyle = FlatStyle.Flat,
            TextAlign = ContentAlignment.MiddleLeft,
            TabStop = true,
            AccessibleName = $"Раздел {title}",
            UseVisualStyleBackColor = false
        };
        ConfigureUnselectedButton(headerButton);
        headerButton.FlatAppearance.BorderSize = 0;
        headerButton.FlatAppearance.MouseOverBackColor =
            UiColors.Sidebar;
        headerButton.FlatAppearance.MouseDownBackColor = UiColors.Sidebar;

        row.Controls.Add(headerButton);
        row.Controls.Add(toggleButton);

        var category = new NavigationCategoryEntry(
            row,
            toggleButton,
            headerButton);
        toggleButton.Click += (_, _) =>
            SetCategoryExpanded(
                category,
                !category.Expanded);
        headerButton.Click += (_, _) =>
        {
            var categoryIndex = _categories.IndexOf(category);
            if (categoryIndex >= 0)
            {
                ActivateCategory(categoryIndex);
            }
        };

        return category;
    }

    private NavigationPageEntry CreatePageEntry(
        NavigationCategoryEntry category,
        SettingsNavigationPage page)
    {
        var button = new NavigationButton(page.Symbol)
        {
            Height = NavigationItemHeight,
            Text = page.Title,
            Font = Font,
            Margin = new Padding(UiSpacing.Small, 0, 0, 0),
            Padding = new Padding(PageIndent, 0, 0, 0),
            FlatStyle = FlatStyle.Flat,
            TextAlign = ContentAlignment.MiddleLeft,
            TabStop = true,
            AccessibleName = page.Title,
            UseVisualStyleBackColor = false,
            AutoEllipsis = false
        };
        ConfigureUnselectedButton(button);
        button.FlatAppearance.BorderSize = 0;

        var container = RegisterPage(page, out var heading);
        var entry = new NavigationPageEntry(
            category,
            button,
            container,
            page.Content,
            heading);
        button.Click += (_, _) =>
            NavigateTo(entry, moveFocus: true);
        button.KeyDown += OnPageKeyDown;
        return entry;
    }

    private Panel RegisterPage(SettingsNavigationPage page, out TableLayoutPanel heading)
    {
        var container = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(UiSpacing.Normal),
            Margin = Padding.Empty,
            Visible = false
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

        heading = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            Margin = new Padding(0, 0, 0, UiSpacing.Normal)
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(new Label
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            Text = page.Title,
            Font = UiFonts.CreateWindowTitle(SystemFonts.MessageBoxFont),
            Margin = Padding.Empty
        }, 0, 0);
        if (page.Description is not null)
        {
            var description = UiControlFactory.CreateHelpLabel(page.Description);
            description.Margin = new Padding(0, UiSpacing.Small / 2, 0, 0);
            heading.Controls.Add(description, 0, 1);
            heading.SetColumnSpan(description, 2);
        }

        page.Content.Dock = DockStyle.Fill;
        page.Content.Margin = Padding.Empty;
        layout.Controls.Add(heading, 0, 0);
        layout.Controls.Add(page.Content, 0, 1);
        container.Controls.Add(layout);
        _contentHost.Controls.Add(container);
        return container;
    }

    private void NavigateTo(
        NavigationPageEntry page,
        bool moveFocus)
    {
        SetCategoryExpanded(page.Category, expanded: true);
        if (_selectedPage is not null &&
            !ReferenceEquals(_selectedPage, page))
        {
            ConfigureUnselectedButton(_selectedPage.Button);
        }

        _selectedPage = page;
        ConfigureSelectedButton(page.Button);
        ShowPage(page);
        _navigationList.ScrollControlIntoView(page.Button);
        if (moveFocus)
        {
            page.Button.Focus();
        }
    }

    private void ShowPage(NavigationPageEntry entry)
    {
        var page = entry.Container;
        if (ReferenceEquals(_currentPage, page))
        {
            return;
        }

        var affected = (_currentPage is null ? LayoutTree(page) : LayoutTree(_currentPage).Concat(LayoutTree(page)))
            .ToArray();
        _contentHost.SuspendLayout();
        foreach (var control in affected) control.SuspendLayout();
        try
        {
            if (_currentPage is not null)
            {
                _currentPage.Visible = false;
            }

            _currentPage = page;
            if (_runtimeStatus is not null)
                entry.Heading.Controls.Add(_runtimeStatus, 1, 0);
            page.Visible = true;
            page.BringToFront();
        }
        finally
        {
            for (var index = affected.Length - 1; index >= 0; index--)
                affected[index].ResumeLayout(performLayout: true);
            _contentHost.ResumeLayout(performLayout: true);
        }

        page.PerformLayout();

        static IEnumerable<Control> LayoutTree(Control root)
        {
            yield return root;
            foreach (Control child in root.Controls)
                foreach (var item in LayoutTree(child)) yield return item;
        }
    }

    private void SetCategoryExpanded(
        NavigationCategoryEntry category,
        bool expanded)
    {
        if (category.Expanded == expanded)
        {
            return;
        }

        category.Expanded = expanded;
        category.ToggleButton.Text = expanded ? "⊟" : "⊞";
        category.ToggleButton.AccessibleName = expanded
            ? $"Свернуть раздел {category.HeaderButton.Text}"
            : $"Развернуть раздел {category.HeaderButton.Text}";
        _navigationList.SuspendLayout();
        try
        {
            foreach (var page in category.Pages)
            {
                page.Button.Visible = expanded;
            }
        }
        finally
        {
            _navigationList.ResumeLayout(performLayout: true);
        }

        ResizeNavigationRows();
    }

    private void OnPageKeyDown(
        object? sender,
        KeyEventArgs eventArgs)
    {
        if (eventArgs.Modifiers != Keys.None || !NavigateByKey(eventArgs.KeyCode, sender as Button))
        {
            return;
        }

        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;
    }

    private bool NavigateByKey(Keys keyCode, Button? focusedButton = null)
    {
        if (keyCode is not (
                Keys.Up or Keys.Down or Keys.Home or Keys.End))
        {
            return false;
        }

        var visiblePages = _pages
            .Where(page => page.Category.Expanded)
            .ToArray();
        if (visiblePages.Length == 0)
        {
            return true;
        }

        var currentIndex = focusedButton is null
            ? Array.IndexOf(visiblePages, _selectedPage)
            : Array.FindIndex(visiblePages, page => ReferenceEquals(page.Button, focusedButton));
        var targetIndex = keyCode switch
        {
            Keys.Home => 0,
            Keys.End => visiblePages.Length - 1,
            Keys.Up => Math.Max(0, currentIndex - 1),
            _ => Math.Min(
                visiblePages.Length - 1,
                Math.Max(0, currentIndex + 1))
        };
        NavigateTo(
            visiblePages[targetIndex],
            moveFocus: true);
        return true;
    }

    private static void ConfigureUnselectedButton(Button button)
    {
        button.BackColor = UiColors.Sidebar;
        button.ForeColor = UiColors.DialogText;
        button.FlatAppearance.MouseOverBackColor =
            UiColors.InformationSurface;
        button.FlatAppearance.MouseDownBackColor =
            UiColors.InformationSurface;
    }

    private static void ConfigureSelectedButton(Button button)
    {
        button.BackColor = UiColors.Selection;
        button.ForeColor = UiColors.SelectionText;
        button.FlatAppearance.MouseOverBackColor =
            UiColors.Selection;
        button.FlatAppearance.MouseDownBackColor =
            UiColors.Selection;
        button.Invalidate();
    }

    protected override void OnFontChanged(EventArgs eventArgs)
    {
        base.OnFontChanged(eventArgs);
        if (_navigationList is null)
        {
            return;
        }

        RefreshNavigationAppearance();
    }

    private void RefreshNavigationAppearance()
    {
        var previousFont = _categoryFont;
        _categoryFont = UiFonts.CreateEmphasis(Font);
        foreach (var category in _categories)
        {
            category.HeaderRow.Height = NavigationItemHeight;
            category.HeaderButton.Font = _categoryFont;
            category.ToggleButton.Font = Font;
        }

        foreach (var page in _pages)
        {
            page.Button.Height = NavigationItemHeight;
            page.Button.Font = Font;
        }

        previousFont?.Dispose();
        UpdateNavigationWidth();
        ResizeNavigationRows();
    }

    private int NavigationItemHeight =>
        Math.Max(26 * DeviceDpi / 96, Font.Height + UiSpacing.Small);

    private void UpdateNavigationWidth()
    {
        const TextFormatFlags measureFlags =
            TextFormatFlags.NoPrefix |
            TextFormatFlags.SingleLine;
        var categoryWidth = _categories.Count == 0
            ? 0
            : _categories.Max(category =>
                category.ToggleButton.Width +
                category.HeaderButton.Padding.Horizontal +
                TextRenderer.MeasureText(
                    category.HeaderButton.Text,
                    category.HeaderButton.Font,
                    Size.Empty,
                    measureFlags).Width +
                UiSpacing.Small);
        var pageWidth = _pages.Count == 0
            ? 0
            : _pages.Max(page =>
                page.Button.Margin.Horizontal +
                page.Button.Padding.Horizontal +
                TextRenderer.MeasureText(
                    page.Button.Text,
                    page.Button.Font,
                    Size.Empty,
                    measureFlags).Width +
                UiSpacing.Small);
        _navigationPanel.Width = Math.Max(
            MinimumNavigationWidth,
            Math.Max(categoryWidth, pageWidth) +
            _navigationPanel.Padding.Horizontal);
    }

    private void ResizeNavigationRows()
    {
        if (_navigationList is null || _resizingRows)
        {
            return;
        }

        _resizingRows = true;
        _navigationList.SuspendLayout();
        try
        {
            var rows = _categories.Count +
                _categories.Where(category => category.Expanded).Sum(category => category.Pages.Count);
            var minimumHeight = Font.Height + 4 * DeviceDpi / 96;
            var availableHeight = _navigationList.ClientSize.Height;
            var compactHeight = rows > 0
                ? Math.Min(NavigationItemHeight, availableHeight / rows)
                : NavigationItemHeight;
            var height = Math.Max(minimumHeight, compactHeight);
            var scroll = rows * height > availableHeight;
            if (_navigationList.AutoScroll != scroll)
            {
                _navigationList.AutoScroll = scroll;
            }
            var width = Math.Max(0, _navigationList.Width -
                (scroll ? SystemInformation.VerticalScrollBarWidth : 0));
            foreach (var category in _categories)
            {
                var size = new Size(width, height);
                if (category.HeaderRow.Size != size)
                {
                    category.HeaderRow.Size = size;
                }
            }

            foreach (var page in _pages)
            {
                var size = new Size(
                    Math.Max(0, width - page.Button.Margin.Horizontal), height);
                if (page.Button.Size != size)
                {
                    page.Button.Size = size;
                }
            }
        }
        finally
        {
            _navigationList.ResumeLayout(performLayout: true);
            _resizingRows = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _categoryFont?.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed class NavigationCategoryEntry(
        Panel headerRow,
        Button toggleButton,
        Button headerButton)
    {
        public Panel HeaderRow { get; } = headerRow;

        public Button ToggleButton { get; } = toggleButton;

        public Button HeaderButton { get; } = headerButton;

        public List<NavigationPageEntry> Pages { get; } = [];

        public bool Expanded { get; set; }
    }

    private sealed class NavigationPageEntry(
        NavigationCategoryEntry category,
        Button button,
        Panel container,
        Control content,
        TableLayoutPanel heading)
    {
        public NavigationCategoryEntry Category { get; } = category;

        public Button Button { get; } = button;

        public Panel Container { get; } = container;

        public Control Content { get; } = content;

        public TableLayoutPanel Heading { get; } = heading;
    }

    private sealed class NavigationButton(string? symbol) : Button
    {
        protected override bool IsInputKey(Keys keyData) =>
            keyData is Keys.Up or Keys.Down or Keys.Home or Keys.End || base.IsInputKey(keyData);

        protected override void OnPaint(PaintEventArgs eventArgs)
        {
            base.OnPaint(eventArgs);
            if (symbol is not null)
            {
                var iconBounds = new Rectangle(0, 0, Padding.Left, Height);
                TextRenderer.DrawText(eventArgs.Graphics, symbol, Font, iconBounds, ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
            }
        }
    }

    private sealed class CategoryToggleButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var size = Math.Max(11, 11 * DeviceDpi / 96);
            var bounds = new Rectangle((Width - size) / 2, (Height - size) / 2, size - 1, size - 1);
            using var background = new SolidBrush(BackColor);
            e.Graphics.FillRectangle(background, Rectangle.Inflate(bounds, 1, 1));
            using var pen = new Pen(ForeColor, Math.Max(1, DeviceDpi / 96));
            var smoothing = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            e.Graphics.DrawRectangle(pen, bounds);
            var inset = Math.Max(3, size / 4);
            var centerX = bounds.Left + size / 2;
            var centerY = bounds.Top + size / 2;
            e.Graphics.DrawLine(pen, bounds.Left + inset, centerY, bounds.Right - inset, centerY);
            if (Text == "⊞")
                e.Graphics.DrawLine(pen, centerX, bounds.Top + inset, centerX, bounds.Bottom - inset);
            e.Graphics.SmoothingMode = smoothing;
        }
    }
}
