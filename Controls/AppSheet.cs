using CommunityToolkit.Maui.Views;
using Microsoft.Maui.Controls.Shapes;

namespace RunWise.Controls;

// The app's own pop-up (instead of the plain system dialogs): an icon, a title, a message, an
// optional text box with its error shown underneath, and big buttons. Destructive actions are red.
//   await AppSheet.ConfirmAsync(page, "Log out?", "...", "Log out", danger: true, icon: AppSheet.Icons.Logout)
//   await AppSheet.AskAsync(page, ..., submit: async text => error or null)
public sealed class AppSheet : Popup
{
    public static class Icons
    {
        public const string Logout = "M14 4 H19 V20 H14 M10 8 L6 12 L10 16 M6 12 H15";
        public const string Mail = "M3 6 H21 V18 H3 Z M3 6 L12 13 L21 6";
        public const string Warning = "M12 3 L22 20 H2 Z M12 9 V14 M12 17 V17.5";
        public const string Check = "M12 3 A9 9 0 1 0 12.01 3 Z M8 12 L11 15 L16 9";
    }

    private static readonly Color Primary = Color.FromArgb("#4A6CF7");
    private static readonly Color PrimarySoft = Color.FromArgb("#E8EDFF");
    private static readonly Color Danger = Color.FromArgb("#C62F3A");
    private static readonly Color DangerSoft = Color.FromArgb("#FDECEC");
    private static readonly Color TextDark = Color.FromArgb("#1B2237");
    private static readonly Color TextMuted = Color.FromArgb("#7C8496");
    private static readonly Color FieldStroke = Color.FromArgb("#E6EAF3");

    private readonly Entry? _entry;
    private readonly Border? _field;
    private readonly Label _error;
    private readonly Button _confirm;
    private readonly ActivityIndicator _busy;
    private readonly Func<string, Task<string?>>? _submit;

    private AppSheet(string title, string message, string confirmText, string? cancelText, bool danger, string icon,
        string? placeholder, string? initialText, Keyboard? keyboard, Func<string, Task<string?>>? submit)
    {
        _submit = submit;
        _confirmText = confirmText;
        Color = Colors.Transparent;
        CanBeDismissedByTappingOutsideOfPopup = true;
        ResultWhenUserTapsOutsideOfPopup = null;
        var width = Math.Min(380, (DeviceDisplay.MainDisplayInfo.Width / DeviceDisplay.MainDisplayInfo.Density) - 32);

        var accent = danger ? Danger : Primary;

        var iconBox = new Border
        {
            WidthRequest = 60, HeightRequest = 60, StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 30 },
            BackgroundColor = danger ? DangerSoft : PrimarySoft,
            HorizontalOptions = LayoutOptions.Center,
            Content = new Microsoft.Maui.Controls.Shapes.Path
            {
                Data = (Geometry)new PathGeometryConverter().ConvertFromInvariantString(icon)!,
                WidthRequest = 26, HeightRequest = 26, Aspect = Stretch.Uniform,
                Stroke = new SolidColorBrush(accent), StrokeThickness = 2,
                StrokeLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center
            }
        };

        var stack = new VerticalStackLayout { Spacing = 14 };
        stack.Add(iconBox);
        stack.Add(new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                new Label { Text = title, FontSize = 19, FontAttributes = FontAttributes.Bold, TextColor = TextDark,
                            HorizontalTextAlignment = TextAlignment.Center, AutomationId = "SheetTitle" },
                new Label { Text = message, FontSize = 14, TextColor = TextMuted, LineBreakMode = LineBreakMode.WordWrap,
                            HorizontalTextAlignment = TextAlignment.Center, AutomationId = "SheetMessage" }
            }
        });

        if (placeholder != null)
        {
            _entry = new Entry
            {
                Placeholder = placeholder, Text = initialText ?? "", Keyboard = keyboard ?? Keyboard.Default,
                FontSize = 16, TextColor = TextDark, PlaceholderColor = Color.FromArgb("#B4BAC8"),
                IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, ReturnType = ReturnType.Go,
                AutomationId = "SheetEntry"
            };
            _entry.Completed += async (_, _) => await OnConfirmAsync();
            _entry.TextChanged += (_, _) => ShowError(null);
            _field = new Border
            {
                Stroke = FieldStroke, StrokeThickness = 1.5, BackgroundColor = Color.FromArgb("#F8F9FC"),
                StrokeShape = new RoundRectangle { CornerRadius = 12 }, Padding = new Thickness(12, 2),
                Content = _entry
            };
            stack.Add(_field);
        }

        _error = new Label { FontSize = 13, TextColor = Danger, IsVisible = false, LineBreakMode = LineBreakMode.WordWrap,
                             HorizontalTextAlignment = TextAlignment.Center, Margin = new Thickness(0, -6, 0, 0),
                             AutomationId = "SheetErrorLabel" };
        stack.Add(_error);

        _confirm = new Button
        {
            Text = confirmText, BackgroundColor = accent, TextColor = Colors.White, FontSize = 15,
            FontAttributes = FontAttributes.Bold, CornerRadius = 14, HeightRequest = 48,
            AutomationId = "SheetConfirmButton"
        };
        _confirm.Clicked += async (_, _) => await OnConfirmAsync();
        _busy = new ActivityIndicator { Color = Colors.White, IsRunning = false, IsVisible = false, WidthRequest = 22, HeightRequest = 22,
                                        HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center, InputTransparent = true };

        var buttons = new VerticalStackLayout { Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        buttons.Add(new Grid { Children = { _confirm, _busy } });
        if (cancelText != null)
        {
            var cancel = new Button
            {
                Text = cancelText, BackgroundColor = Colors.Transparent, TextColor = TextDark, FontSize = 15,
                FontAttributes = FontAttributes.Bold, HeightRequest = 44
            };
            cancel.Clicked += async (_, _) => await CloseAsync(null);
            buttons.Add(cancel);
        }
        stack.Add(buttons);

        Content = new Border
        {
            WidthRequest = width,
            BackgroundColor = Colors.White, StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = 26 },
            Padding = new Thickness(20, 22, 20, 14),
            Content = stack
        };

        if (_entry != null)
            Opened += (_, _) => MainThread.BeginInvokeOnMainThread(() => _entry.Focus());
    }

    private bool _working;

    private async Task OnConfirmAsync()
    {
        if (_working) return;
        if (_entry == null) { await CloseAsync(true); return; }

        var text = _entry.Text?.Trim() ?? "";
        if (_submit == null) { await CloseAsync(text); return; }

        // the action runs inside the pop-up: a spinner on the button, errors shown underneath
        _working = true;
        _confirm.Text = "";
        _busy.IsVisible = _busy.IsRunning = true;
        _entry.IsEnabled = false;
        string? error;
        try { error = await _submit(text); }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            _busy.IsVisible = _busy.IsRunning = false;
            _entry.IsEnabled = true;
            _working = false;
        }
        _confirm.Text = _confirmText;

        if (error == null) { await CloseAsync(text); return; }
        ShowError(error);
        _entry.Focus();
    }

    private string _confirmText = "";

    private void ShowError(string? error)
    {
        _error.Text = error ?? "";
        _error.IsVisible = error != null;
        if (_field != null) _field.Stroke = error != null ? Danger : FieldStroke;
    }

    // ---------- How pages use it ----------

    // true = confirmed; false = cancelled or tapped outside
    public static async Task<bool> ConfirmAsync(Page page, string title, string message, string confirmText,
        string cancelText = "Cancel", bool danger = false, string? icon = null)
    {
        var sheet = new AppSheet(title, message, confirmText, cancelText, danger, icon ?? Icons.Warning, null, null, null, null);
        return await page.ShowPopupAsync(sheet) is true;
    }

    // A message with one OK button (error = red warning icon, otherwise a blue check)
    public static async Task AlertAsync(Page page, string title, string message, bool error = false, string ok = "OK")
    {
        var sheet = new AppSheet(title, message, ok, null, error, error ? Icons.Warning : Icons.Check, null, null, null, null);
        await page.ShowPopupAsync(sheet);
    }

    // Asks for one line of text. submit runs with the pop-up still open: return null when it worked
    // (the pop-up closes and the text is returned) or an error to show under the box. Null = cancelled.
    public static async Task<string?> AskAsync(Page page, string title, string message, string placeholder, string confirmText,
        Func<string, Task<string?>> submit, string? initialText = null, Keyboard? keyboard = null, string icon = Icons.Mail)
    {
        var sheet = new AppSheet(title, message, confirmText, "Cancel", false, icon, placeholder, initialText, keyboard, submit);
        return await page.ShowPopupAsync(sheet) as string;
    }
}
