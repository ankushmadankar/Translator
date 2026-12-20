using System.Windows;
using System.Windows.Input;

namespace Translator.Behaviors;

/// <summary>
/// Attached behavior that executes a command on mouse press and another command on release or lost capture.
/// </summary>
public static class PressAndHold
{
    /// <summary>
    /// Identifies the attached command executed when the left mouse button is pressed.
    /// </summary>
    public static readonly DependencyProperty PressCommandProperty = DependencyProperty.RegisterAttached(
        "PressCommand",
        typeof(ICommand),
        typeof(PressAndHold),
        new PropertyMetadata(null, Attach));

    /// <summary>
    /// Identifies the attached command executed when the left mouse button is released or capture is lost.
    /// </summary>
    public static readonly DependencyProperty ReleaseCommandProperty = DependencyProperty.RegisterAttached(
        "ReleaseCommand",
        typeof(ICommand),
        typeof(PressAndHold),
        new PropertyMetadata(null, Attach));

    // Tracks whether the element initiated a press so Release only fires once per press.
    private static readonly DependencyProperty IsDownProperty = DependencyProperty.RegisterAttached(
        "IsDown",
        typeof(bool),
        typeof(PressAndHold),
        new PropertyMetadata(false));

    /// <summary>
    /// Gets the command executed when the target element is pressed.
    /// </summary>
    public static ICommand? GetPressCommand(DependencyObject target)
    {
        return (ICommand?)target.GetValue(PressCommandProperty);
    }

    /// <summary>
    /// Sets the command executed when the target element is pressed.
    /// </summary>
    public static void SetPressCommand(DependencyObject target, ICommand? value)
    {
        target.SetValue(PressCommandProperty, value);
    }

    /// <summary>
    /// Gets the command executed when the target element is released or loses mouse capture.
    /// </summary>
    public static ICommand? GetReleaseCommand(DependencyObject target)
    {
        return (ICommand?)target.GetValue(ReleaseCommandProperty);
    }

    /// <summary>
    /// Sets the command executed when the target element is released or loses mouse capture.
    /// </summary>
    public static void SetReleaseCommand(DependencyObject target, ICommand? value)
    {
        target.SetValue(ReleaseCommandProperty, value);
    }

    private static void Attach(DependencyObject target, DependencyPropertyChangedEventArgs _)
    {
        if (target is not UIElement element)
        {
            return;
        }

        // Detach before attaching to prevent duplicate subscriptions when both properties are set.
        element.PreviewMouseLeftButtonDown -= OnDown;
        element.PreviewMouseLeftButtonUp -= OnUp;
        element.LostMouseCapture -= OnLostCapture;

        element.PreviewMouseLeftButtonDown += OnDown;
        element.PreviewMouseLeftButtonUp += OnUp;
        element.LostMouseCapture += OnLostCapture;
    }

    private static void OnDown(object sender, MouseButtonEventArgs _)
    {
        if (sender is not UIElement element || !element.IsEnabled)
        {
            return;
        }

        element.SetValue(IsDownProperty, true);
        element.CaptureMouse();
        Run(GetPressCommand(element));
    }

    private static void OnUp(object sender, MouseButtonEventArgs _)
    {
        Release(sender);
    }

    private static void OnLostCapture(object sender, MouseEventArgs _)
    {
        Release(sender);
    }

    private static void Release(object sender)
    {
        if (sender is not UIElement element || !(bool)element.GetValue(IsDownProperty))
        {
            return;
        }

        element.SetValue(IsDownProperty, false);

        if (element.IsMouseCaptured)
        {
            element.ReleaseMouseCapture();
        }

        Run(GetReleaseCommand(element));
    }

    private static void Run(ICommand? command)
    {
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }
}
