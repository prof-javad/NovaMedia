using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace Lumina.Tests;

public class JustifiedWrapPanelTests
{
    static void RunSta(Action body)
    {
        Exception? err = null;
        var t = new Thread(() => { try { body(); } catch (Exception e) { err = e; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(err).Throw();
    }

    [Fact]
    public void LastIncompleteRowUsesSameGapAndAlignsUnderPreviousRow()
    {
        RunSta(() =>
        {
            var panel = new JustifiedWrapPanel();
            // 6 items of width 100 on a width of 440 -> row 1 holds 4 items (gap = 40/3), row 2 holds 2 items.
            var items = new List<Border>();
            for (int i = 0; i < 6; i++)
            {
                var b = new Border { Width = 100, Height = 150 };
                items.Add(b);
                panel.Children.Add(b);
            }

            panel.Measure(new Size(440, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 440, 300));

            double RowGap(Border a, Border b) =>
                b.TranslatePoint(new Point(0, 0), panel).X - a.TranslatePoint(new Point(0, 0), panel).X - a.Width;

            var row1Gap = RowGap(items[0], items[1]);
            var row2Gap = RowGap(items[4], items[5]);

            Assert.Equal(40.0 / 3.0, row1Gap, precision: 2);
            Assert.Equal(row1Gap, row2Gap, precision: 2);
            Assert.Equal(items[0].TranslatePoint(new Point(0, 0), panel).X, items[4].TranslatePoint(new Point(0, 0), panel).X, precision: 2);
            Assert.Equal(items[1].TranslatePoint(new Point(0, 0), panel).X, items[5].TranslatePoint(new Point(0, 0), panel).X, precision: 2);
        });
    }

    [Fact]
    public void SingleRowKeepsNaturalLeftAlignedSpacing()
    {
        RunSta(() =>
        {
            var panel = new JustifiedWrapPanel();
            var a = new Border { Width = 100, Height = 150 };
            var b = new Border { Width = 100, Height = 150 };
            panel.Children.Add(a);
            panel.Children.Add(b);

            panel.Measure(new Size(500, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 500, 150));

            Assert.Equal(0, a.TranslatePoint(new Point(0, 0), panel).X, precision: 2);
            Assert.Equal(100, b.TranslatePoint(new Point(0, 0), panel).X, precision: 2);
        });
    }
}
