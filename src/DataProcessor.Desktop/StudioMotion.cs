using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Windows.UI.ViewManagement;

namespace DataProcessor.Desktop;

internal static class StudioMotion
{
    private static readonly UISettings SystemPreferences = new();
    private static bool Enabled(StudioSettings settings) => settings.Current.Motion && SystemPreferences.AnimationsEnabled;

    internal static void AnimateNavigation(NavigationView navigation, StudioSettings settings)
    {
        foreach (var item in navigation.MenuItems.Concat(navigation.FooterMenuItems).OfType<NavigationViewItem>())
        {
            item.PointerEntered += (_, _) => Scale(item.Icon, 1.14f, settings);
            item.PointerExited += (_, _) => Scale(item.Icon, 1, settings);
            item.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) => Scale(item.Icon, 0.92f, settings)), true);
            item.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Scale(item.Icon, 1, settings)), true);
            item.PointerCanceled += (_, _) => Scale(item.Icon, 1, settings);
        }
    }

    internal static void Reveal(FrameworkElement? element, StudioSettings settings)
    {
        if (element is null || !Enabled(settings))
            return;
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, 0.68f);
        animation.InsertKeyFrame(1, 1);
        animation.Duration = TimeSpan.FromMilliseconds(170);
        visual.StartAnimation("Opacity", animation);
    }

    internal static void Busy(FrameworkElement element, bool busy, StudioSettings settings)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.Opacity = 1;
        if (!busy || !Enabled(settings))
            return;
        var animation = visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, 1);
        animation.InsertKeyFrame(0.5f, 0.55f);
        animation.InsertKeyFrame(1, 1);
        animation.Duration = TimeSpan.FromMilliseconds(1550);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation("Opacity", animation);
    }

    private static void Scale(FrameworkElement? icon, float amount, StudioSettings settings)
    {
        if (icon is null || !Enabled(settings))
            return;
        var visual = ElementCompositionPreview.GetElementVisual(icon);
        visual.CenterPoint = new Vector3((float)icon.ActualWidth / 2, (float)icon.ActualHeight / 2, 0);
        var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
        animation.InsertKeyFrame(1, new Vector3(amount, amount, 1));
        animation.Duration = TimeSpan.FromMilliseconds(125);
        visual.StartAnimation("Scale", animation);
    }
}
