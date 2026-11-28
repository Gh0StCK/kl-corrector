using System.ComponentModel;
using LanguageSwitcher.Input;
using LanguageSwitcher.Settings;

namespace LanguageSwitcher.UI;

internal sealed class HotkeysSettingsControl : UserControl
{
    private readonly HotkeyCaptureTextBox _manualHotkey = new();
    private readonly HotkeyCaptureTextBox _selectionHotkey = new();
    private readonly Label _validationMessage = new();
    private readonly Button _resetButton =
        new SettingsButton("Восстановить сочетания по умолчанию", glyph: DialogGlyphs.Refresh);
    private readonly ToolTip _toolTip = new();
    private HotkeyCaptureTextBox? _lastEdited;
    private bool _loading;

    public HotkeysSettingsControl()
    {
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Margin = Padding.Empty;
        UiControlFactory.SetOwnedFont(this, UiFonts.CreateBody());

        var card = new SettingsCard("Назначение сочетаний", glyph: DialogGlyphs.Keyboard);
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            ColumnCount = 2,
            RowCount = 3,
            Margin = Padding.Empty
        };
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 40F));
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 60F));

        var help = UiControlFactory.CreateHelpLabel(
            "Выбранные сочетания перехватываются глобально. Остальные " +
            "клавиши передаются активному приложению как обычно.");
        help.Margin = new Padding(0, 0, 0, UiSpacing.Small);
        card.Controls.Add(help);

        var captureHint = UiControlFactory.CreateHelpLabel(
            "Нажмите на поле, затем введите новое сочетание клавиш. " +
            "Если нет Break/Pause, используйте F6–F12 с Ctrl, Alt или Shift. " +
            "Escape отменяет изменение.");
        var hintCard = new SettingsCard { BackColor = UiColors.InformationSurface };
        captureHint.Margin = Padding.Empty;
        hintCard.Controls.Add(captureHint);
        card.Controls.Add(hintCard);

        ConfigureCapture(
            _manualHotkey,
            "Исправить последнее слово",
            tabIndex: 0);
        ConfigureCapture(
            _selectionHotkey,
            "Исправить выделенный текст",
            tabIndex: 1);
        layout.Controls.Add(CreateActionLabel(
            "Исправить последнее слово",
            _manualHotkey), 0, 0);
        layout.Controls.Add(SettingsCard.FrameInput(_manualHotkey), 1, 0);
        layout.Controls.Add(CreateActionLabel(
            "Исправить выделенный текст",
            _selectionHotkey), 0, 1);
        layout.Controls.Add(SettingsCard.FrameInput(_selectionHotkey), 1, 1);
        _validationMessage.AutoSize = true;
        _validationMessage.ForeColor = UiColors.Error;
        _validationMessage.Margin =
            new Padding(0, 4, 0, UiSpacing.Small);
        _validationMessage.Visible = false;
        layout.Controls.Add(_validationMessage, 1, 2);
        card.Controls.Add(layout);

        _resetButton.TabIndex = 2;
        _resetButton.Margin =
            new Padding(0, UiSpacing.Small, 0, 0);
        _resetButton.Click += (_, _) =>
        {
            _manualHotkey.Gesture = HotkeyGesture.DefaultManual;
            _selectionHotkey.Gesture =
                HotkeyGesture.DefaultSelection;
            _lastEdited = null;
            OnHotkeyChanged(null);
        };
        card.Controls.Add(_resetButton);

        Controls.Add(card);
    }

    public event Action? Changed;

    public HotkeyGesture? ManualHotkey => _manualHotkey.Gesture;

    public HotkeyGesture? SelectionHotkey =>
        _selectionHotkey.Gesture;

    public bool IsValid =>
        ManualHotkey is not null &&
        SelectionHotkey is not null &&
        AreDistinct(
            ManualHotkey,
            SelectionHotkey);

    public void FocusFirstInvalidField()
    {
        var target = ManualHotkey is null
            ? _manualHotkey
            : SelectionHotkey is null
                ? _selectionHotkey
                : _lastEdited ?? _selectionHotkey;
        target.Focus();
    }

    public void LoadHotkeys(
        HotkeyGesture manualHotkey,
        HotkeyGesture selectionHotkey)
    {
        _loading = true;
        try
        {
            _manualHotkey.Gesture = manualHotkey;
            _selectionHotkey.Gesture = selectionHotkey;
            _lastEdited = null;
            RefreshValidation();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ConfigureCapture(
        HotkeyCaptureTextBox capture,
        string accessibleName,
        int tabIndex)
    {
        capture.Anchor =
            AnchorStyles.Left | AnchorStyles.Right;
        capture.AccessibleName = accessibleName;
        capture.TabIndex = tabIndex;
        capture.Margin =
            new Padding(UiSpacing.Small, 0, 0, UiSpacing.Normal);
        capture.GestureChanged += () => OnHotkeyChanged(capture);
        capture.CaptureCanceled += RefreshValidation;
        capture.InvalidGesture += message =>
        {
            _lastEdited = capture;
            capture.BackColor = UiColors.ErrorSurface;
            _validationMessage.Text = message;
            _validationMessage.Visible = true;
        };
        _toolTip.SetToolTip(
            capture,
            "Установите фокус и нажмите Break/Pause или F6–F12 " +
            "с Ctrl, Alt или Shift.");
    }

    private static Label CreateActionLabel(
        string text,
        Control field)
    {
        var label = UiControlFactory.CreateFieldLabel(
            text,
            field);
        label.Anchor = AnchorStyles.Left;
        label.Margin =
            new Padding(0, 0, UiSpacing.Small, UiSpacing.Normal);
        return label;
    }

    private void OnHotkeyChanged(HotkeyCaptureTextBox? edited)
    {
        _lastEdited = edited;
        RefreshValidation();
        if (!_loading)
        {
            Changed?.Invoke();
        }
    }

    private void RefreshValidation()
    {
        _manualHotkey.BackColor = UiColors.Surface;
        _selectionHotkey.BackColor = UiColors.Surface;

        var message =
            ManualHotkey is null ||
            SelectionHotkey is null
            ? "Для каждого действия укажите сочетание."
            : !AreDistinct(
                ManualHotkey,
                SelectionHotkey)
                ? "Сочетания для двух действий должны отличаться."
                : null;

        if (ManualHotkey is null)
        {
            _manualHotkey.BackColor = UiColors.ErrorSurface;
        }

        if (SelectionHotkey is null)
        {
            _selectionHotkey.BackColor = UiColors.ErrorSurface;
        }

        if (message is not null &&
            ManualHotkey is not null &&
            SelectionHotkey is not null)
        {
            (_lastEdited ?? _selectionHotkey).BackColor =
                UiColors.ErrorSurface;
        }

        _validationMessage.Text = message ?? string.Empty;
        _validationMessage.Visible = message is not null;
    }

    private static bool AreDistinct(
        HotkeyGesture manual,
        HotkeyGesture selection) =>
        !manual.Matches(
            selection.VirtualKeyCode,
            selection.Modifiers);
}

internal sealed class HotkeyCaptureTextBox : TextBox
{
    private HotkeyGesture? _gesture;
    private HotkeyGesture? _gestureBeforeCapture;
    private bool _capturing;

    public HotkeyCaptureTextBox()
    {
        ReadOnly = true;
        ShortcutsEnabled = false;
        Cursor = Cursors.IBeam;
        TextAlign = HorizontalAlignment.Left;
    }

    public event Action? GestureChanged;

    public event Action? CaptureCanceled;

    public event Action<string>? InvalidGesture;

    [Browsable(false)]
    [DesignerSerializationVisibility(
        DesignerSerializationVisibility.Hidden)]
    public HotkeyGesture? Gesture
    {
        get => _gesture;
        set
        {
            _gesture = value is null
                ? null
                : Normalize(value);
            UpdateDisplayedText();
        }
    }

    protected override void OnEnter(EventArgs eventArgs)
    {
        base.OnEnter(eventArgs);
        _gestureBeforeCapture = _gesture;
        _capturing = true;
        Text = "Нажмите сочетание…";
    }

    protected override void OnKeyDown(KeyEventArgs eventArgs)
    {
        eventArgs.Handled = true;
        eventArgs.SuppressKeyPress = true;

        if (eventArgs.KeyCode == Keys.Escape)
        {
            _capturing = false;
            Gesture = _gestureBeforeCapture;
            CaptureCanceled?.Invoke();
            return;
        }

        if (eventArgs.KeyCode is Keys.Back or Keys.Delete)
        {
            _capturing = false;
            Gesture = null;
            GestureChanged?.Invoke();
            return;
        }

        if (eventArgs.KeyCode is
            Keys.ControlKey or
            Keys.LControlKey or
            Keys.RControlKey or
            Keys.ShiftKey or
            Keys.LShiftKey or
            Keys.RShiftKey or
            Keys.Menu or
            Keys.LMenu or
            Keys.RMenu or
            Keys.LWin or
            Keys.RWin)
        {
            return;
        }

        var virtualKeyCode = eventArgs.KeyCode switch
        {
            Keys.Pause or Keys.Cancel => 0x13U,
            >= Keys.F6 and <= Keys.F12 =>
                (uint)eventArgs.KeyCode,
            _ => 0U
        };
        if (virtualKeyCode == 0)
        {
            InvalidGesture?.Invoke(
                "Поддерживаются Break/Pause и F6–F12 с Ctrl, Alt или Shift.");
            return;
        }

        var modifiers = KeyboardModifiers.None;
        if (eventArgs.Control)
        {
            modifiers |= KeyboardModifiers.Control;
        }

        if (eventArgs.Alt)
        {
            modifiers |= KeyboardModifiers.Alt;
        }

        if (eventArgs.Shift)
        {
            modifiers |= KeyboardModifiers.Shift;
        }

        _capturing = false;
        Gesture = new HotkeyGesture(virtualKeyCode, modifiers);
        GestureChanged?.Invoke();
    }

    protected override void OnLeave(EventArgs eventArgs)
    {
        _capturing = false;
        UpdateDisplayedText();
        base.OnLeave(eventArgs);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        var keyCode = keyData & Keys.KeyCode;
        return keyCode is
            Keys.Pause or
            Keys.Cancel or
            Keys.F6 or
            Keys.F7 or
            Keys.F8 or
            Keys.F9 or
            Keys.F10 or
            Keys.F11 or
            Keys.F12 or
            Keys.Escape or
            Keys.Back or
            Keys.Delete ||
            base.IsInputKey(keyData);
    }

    private static HotkeyGesture Normalize(HotkeyGesture gesture) =>
        gesture.VirtualKeyCode == 0x03
            ? gesture with { VirtualKeyCode = 0x13 }
            : gesture;

    private void UpdateDisplayedText()
    {
        if (_capturing)
        {
            return;
        }

        Text = _gesture is null
            ? "Не назначено"
            : HotkeyDisplayFormatter.Format(_gesture);
    }
}

internal static class HotkeyDisplayFormatter
{
    public static string Format(HotkeyGesture hotkey)
    {
        var parts = new List<string>();
        if (hotkey.Modifiers.HasFlag(KeyboardModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (hotkey.Modifiers.HasFlag(KeyboardModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (hotkey.Modifiers.HasFlag(KeyboardModifiers.Shift))
        {
            parts.Add("Shift");
        }

        parts.Add(hotkey.VirtualKeyCode switch
        {
            0x03 or 0x13 => "Break",
            >= 0x70 and <= 0x7B =>
                $"F{hotkey.VirtualKeyCode - 0x6F}",
            _ => $"VK_{hotkey.VirtualKeyCode:X2}"
        });
        return string.Join(" + ", parts);
    }
}
