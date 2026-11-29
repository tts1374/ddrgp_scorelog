using System.Windows;
using System.Windows.Controls;
using DDRGpScoreViewer.Models;
using Size = System.Windows.Size;

namespace DDRGpScoreViewer.Controls;

public sealed class JudgementBarPanel : System.Windows.Controls.Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement segment in InternalChildren)
        {
            segment.Measure(new Size(0, availableSize.Height));
        }

        return new Size();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var total = InternalChildren.Cast<UIElement>().Sum(Weight);
        var x = 0d;
        foreach (UIElement segment in InternalChildren)
        {
            var width = total == 0 ? 0 : finalSize.Width * (Weight(segment) / total);
            segment.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width;
        }

        return finalSize;
    }

    private static double Weight(UIElement segment) =>
        segment is ContentPresenter { Content: JudgementBreakdownItem judgement }
            ? Math.Max(0, judgement.Value.GetValueOrDefault())
            : 0;
}
