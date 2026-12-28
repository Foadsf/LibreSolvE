using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using ScottPlot;
using ScottPlot.Avalonia;

namespace LibreSolvE.GUI.Views
{
    /// <summary>An interactive plot that can be bound to.</summary>
    public partial class ScottPlotView : UserControl
    {
        public static readonly StyledProperty<Plot?> PlotSourceProperty =
            AvaloniaProperty.Register<ScottPlotView, Plot?>(nameof(PlotSource));

        public Plot? PlotSource
        {
            get => GetValue(PlotSourceProperty);
            set => SetValue(PlotSourceProperty, value);
        }

        public ScottPlotView() => AvaloniaXamlLoader.Load(this);

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property != PlotSourceProperty || this.FindControl<AvaPlot>("AvaPlotControl") is not { } control) return;
            control.Reset(PlotSource ?? new Plot());
            control.Refresh();
        }
    }
}
