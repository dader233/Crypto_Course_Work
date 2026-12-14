using System.Windows;
using System.Windows.Controls;

namespace Messenger.Client.Behaviors;

public static class PasswordBoxBinding
{
    public static readonly DependencyProperty BoundPasswordProperty =
        DependencyProperty.RegisterAttached(
            "BoundPassword",
            typeof(string),
            typeof(PasswordBoxBinding),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnBoundPasswordChanged));

    public static readonly DependencyProperty BindPasswordProperty =
        DependencyProperty.RegisterAttached(
            "BindPassword",
            typeof(bool),
            typeof(PasswordBoxBinding),
            new PropertyMetadata(false, OnBindPasswordChanged));

    public static string GetBoundPassword(DependencyObject element)
    {
        return (string)element.GetValue(BoundPasswordProperty);
    }

    public static void SetBoundPassword(DependencyObject element, string value)
    {
        element.SetValue(BoundPasswordProperty, value);
    }

    public static bool GetBindPassword(DependencyObject element)
    {
        return (bool)element.GetValue(BindPasswordProperty);
    }

    public static void SetBindPassword(DependencyObject element, bool value)
    {
        element.SetValue(BindPasswordProperty, value);
    }

    private static void OnBindPasswordChanged(
        DependencyObject element,
        DependencyPropertyChangedEventArgs args)
    {
        if (element is not PasswordBox passwordBox)
        {
            return;
        }

        if (args.OldValue is true)
        {
            passwordBox.PasswordChanged -= OnPasswordChanged;
        }

        if (args.NewValue is true)
        {
            passwordBox.PasswordChanged += OnPasswordChanged;
            passwordBox.Password = GetBoundPassword(passwordBox);
        }
    }

    private static void OnBoundPasswordChanged(
        DependencyObject element,
        DependencyPropertyChangedEventArgs args)
    {
        if (element is not PasswordBox passwordBox
            || !GetBindPassword(passwordBox)
            || args.NewValue is not string password
            || string.Equals(passwordBox.Password, password, StringComparison.Ordinal))
        {
            return;
        }

        passwordBox.Password = password;
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs args)
    {
        if (sender is PasswordBox passwordBox)
        {
            SetBoundPassword(passwordBox, passwordBox.Password);
        }
    }
}
