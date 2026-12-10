using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;

namespace CineBook.Controls;

/// <summary>
/// Viền focus chỉ hiện khi người dùng di chuyển bằng bàn phím. WPF cũng đặt IsKeyboardFocused khi bấm chuột,
/// nên template dùng ShowRing thay vì IsKeyboardFocused để viền không bị giữ lại sau khi bấm.
/// </summary>
public static class KeyboardFocus
{
    private static readonly DependencyPropertyKey ShowRingKey = DependencyProperty.RegisterAttachedReadOnly(
        "ShowRing", typeof(bool), typeof(KeyboardFocus), new PropertyMetadata(false));

    public static readonly DependencyProperty ShowRingProperty = ShowRingKey.DependencyProperty;

    public static bool GetShowRing(DependencyObject element) => (bool)element.GetValue(ShowRingProperty);

    [ModuleInitializer]
    internal static void Register()
    {
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnGotFocus), true);
        EventManager.RegisterClassHandler(typeof(UIElement), Keyboard.LostKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnLostFocus), true);
        EventManager.RegisterClassHandler(typeof(UIElement), Mouse.PreviewMouseDownEvent,
            new MouseButtonEventHandler(OnMouseDown), true);
    }

    private static void OnGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // OldFocus null: focus quay lại khi cửa sổ được kích hoạt lại, giữ nguyên trạng thái trước đó.
        if (!ReferenceEquals(sender, e.NewFocus) || e.OldFocus is null) return;
        ((UIElement)sender).SetValue(ShowRingKey, InputManager.Current.MostRecentInputDevice is KeyboardDevice);
    }

    private static void OnLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // NewFocus null: cả cửa sổ mất focus, chưa chuyển sang control khác.
        if (ReferenceEquals(sender, e.OldFocus) && e.NewFocus is not null)
            ((UIElement)sender).ClearValue(ShowRingKey);
    }

    private static void OnMouseDown(object sender, MouseButtonEventArgs e) => ((UIElement)sender).ClearValue(ShowRingKey);
}
