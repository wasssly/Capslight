using System.Windows;
using System.Windows.Controls;
using Capslight.Core;

namespace Capslight.Activities.Home;

/// <summary>Вид острова, пока над ним тащат файлы. Ширину подбирает под подпись, чтобы она не обрезалась.</summary>
public partial class DropView : UserControl
{
    public DropView()
    {
        InitializeComponent();
        Apply();
        Loc.Changed += Apply;
    }

    public Size PreferredSize { get; private set; } = new(300, 64);

    private void Apply()
    {
        var text = Loc.T("shelf.drop");
        Hint.Text = text;

        // иконка 22 + зазор 10 + поля рамки 2x10 + запас по краям 2x28
        var width = TextMeasure.Width(text, 13, FontWeights.Bold) + 22 + 10 + 20 + 56;
        PreferredSize = new Size(Math.Max(260, width), 64);
    }
}
