using System.Windows;
using System.Windows.Controls;

namespace CineBook.Helpers;

public static class FormField
{
    public static readonly DependencyProperty HasInputProperty = DependencyProperty.RegisterAttached(
        "HasInput", typeof(bool), typeof(FormField), new PropertyMetadata(false));
    public static readonly DependencyProperty CredentialsRejectedProperty = DependencyProperty.RegisterAttached(
        "CredentialsRejected", typeof(bool), typeof(FormField), new PropertyMetadata(false));
    public static readonly DependencyProperty FormatBirthDateProperty = DependencyProperty.RegisterAttached(
        "FormatBirthDate", typeof(bool), typeof(FormField), new PropertyMetadata(false, OnFormatBirthDateChanged));

    public static bool GetHasInput(DependencyObject element) => (bool)element.GetValue(HasInputProperty);
    public static void SetHasInput(DependencyObject element, bool value) => element.SetValue(HasInputProperty, value);
    public static bool GetCredentialsRejected(DependencyObject element) => (bool)element.GetValue(CredentialsRejectedProperty);
    public static void SetCredentialsRejected(DependencyObject element, bool value) => element.SetValue(CredentialsRejectedProperty, value);
    public static bool GetFormatBirthDate(DependencyObject element) => (bool)element.GetValue(FormatBirthDateProperty);
    public static void SetFormatBirthDate(DependencyObject element, bool value) => element.SetValue(FormatBirthDateProperty, value);

    private static void OnFormatBirthDateChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox input) return;
        if ((bool)e.NewValue) input.TextChanged += OnBirthDateChanged;
        else input.TextChanged -= OnBirthDateChanged;
    }

    private static void OnBirthDateChanged(object sender, TextChangedEventArgs e)
    {
        var input = (TextBox)sender;
        var digitsBeforeCaret = input.Text.Take(input.CaretIndex).Count(char.IsAsciiDigit);
        var digits = new string(input.Text.Where(char.IsAsciiDigit).Take(8).ToArray());
        var formatted = digits.Length switch
        {
            > 4 => $"{digits[..2]}/{digits[2..4]}/{digits[4..]}",
            > 2 => $"{digits[..2]}/{digits[2..]}",
            _ => digits
        };
        if (input.Text == formatted) return;

        input.SetCurrentValue(TextBox.TextProperty, formatted);
        input.CaretIndex = Math.Min(formatted.Length, digitsBeforeCaret + (digitsBeforeCaret > 2 ? 1 : 0) + (digitsBeforeCaret > 4 ? 1 : 0));
    }
}
