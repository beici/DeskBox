using DeskBox.Services;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DeskBox.Controls;

public sealed partial class WidgetShell
{
    private bool _isPersistentAttentionActive;
    private Color _persistentAttentionColor = Colors.Transparent;

    public void SetPersistentAttention(bool active, Color color)
    {
        bool becameActive = active && !_isPersistentAttentionActive;
        _isPersistentAttentionActive = active;
        _persistentAttentionColor = color;
        if (PersistentAttentionBorder.BorderBrush is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            PersistentAttentionBorder.BorderBrush = new SolidColorBrush(color);
        }

        UpdatePersistentAttentionVisual();
        if (becameActive && IsLoaded)
        {
            // Composition 对刚从 Collapsed 实例化的视觉有时不会立即接收
            // 永久动画。边框常驻视觉树，并在下一帧重挂一次动画，确保
            // 番茄钟在已经折叠时完成也能立刻闪烁。
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_isPersistentAttentionActive)
                {
                    UpdatePersistentAttentionVisual();
                }
            });
        }
    }

    private void UpdatePersistentAttentionVisual()
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(
            PersistentAttentionBorder);
        visual.StopAnimation(nameof(Visual.Opacity));

        if (!_isPersistentAttentionActive)
        {
            visual.Opacity = 0;
            return;
        }

        if (PersistentAttentionBorder.BorderBrush is SolidColorBrush brush)
        {
            brush.Color = _persistentAttentionColor;
        }
        else
        {
            PersistentAttentionBorder.BorderBrush =
                new SolidColorBrush(_persistentAttentionColor);
        }

        PersistentAttentionBorder.CornerRadius = BackgroundPlate.CornerRadius;
        visual.Opacity = 1;
        if (!_isHostVisualActivityEnabled ||
            !IsLoaded ||
            !WindowsCompatibilityService.ShouldAnimate)
        {
            return;
        }

        ScalarKeyFrameAnimation animation =
            visual.Compositor.CreateScalarKeyFrameAnimation();
        animation.InsertKeyFrame(0, 1);
        animation.InsertKeyFrame(0.5f, 0.22f);
        animation.InsertKeyFrame(1, 1);
        animation.Duration = TimeSpan.FromMilliseconds(820);
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        visual.StartAnimation(nameof(Visual.Opacity), animation);
    }

    private void StopPersistentAttentionAnimation()
    {
        Visual visual = ElementCompositionPreview.GetElementVisual(
            PersistentAttentionBorder);
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.Opacity = _isPersistentAttentionActive ? 1 : 0;
    }
}
