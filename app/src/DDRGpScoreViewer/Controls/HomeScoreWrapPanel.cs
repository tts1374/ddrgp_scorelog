using System.Windows;
using System.Windows.Controls;
using WpfOrientation = System.Windows.Controls.Orientation;
using Size = System.Windows.Size;

namespace DDRGpScoreViewer.Controls;

public sealed class HomeScoreWrapPanel : WrapPanel
{
    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Orientation == WpfOrientation.Horizontal && InternalChildren.Count == 2)
        {
            var score = InternalChildren[0];
            var deltas = InternalChildren[1];
            var scoreSize = score.DesiredSize;
            var deltaSize = deltas.DesiredSize;
            if (scoreSize.Width + deltaSize.Width <= finalSize.Width)
            {
                var rowHeight = Math.Max(scoreSize.Height, deltaSize.Height);
                score.Arrange(new Rect(0, 0, scoreSize.Width, rowHeight));
                deltas.Arrange(new Rect(finalSize.Width - deltaSize.Width, 0, deltaSize.Width, rowHeight));
                return finalSize;
            }
        }

        return base.ArrangeOverride(finalSize);
    }
}
