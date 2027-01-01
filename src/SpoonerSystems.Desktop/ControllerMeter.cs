using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SpoonerSystems.Desktop;

internal sealed class ControllerMeter : StackPanel
{
    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Value)> meters = [];
    private readonly TextBlock active = new() { TextWrapping=TextWrapping.Wrap,Classes={"cyan"} };
    private readonly Dictionary<string,double> neutral = [];
    private string? previous;
    private readonly TextBlock buttons = new() { TextWrapping = TextWrapping.Wrap, Classes = { "muted" } };

    public ControllerMeter(ControllerSample sample)
    {
        Spacing = 10;
        Children.Add(new TextBlock { Text = sample.Device, Classes = { "cyan" } });
        var axes = new WrapPanel();
        foreach (var name in sample.Axes.Keys)
        {
            var bar = new ProgressBar
            {
                Minimum = name is "triggerl" or "triggerr" ? 0 : -1,
                Maximum = 1, VerticalAlignment = VerticalAlignment.Center
            };
            var value = new TextBlock { TextAlignment = TextAlignment.Right };
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(value, 2);
            axes.Children.Add(new Grid
            {
                Width = 350, Margin = new Thickness(0, 3, 32, 3),
                ColumnDefinitions = new("86,*,62"),
                Children = { new TextBlock { Text = name }, bar, value }
            });
            meters.Add(name, (bar, value));
        }
        Children.Add(axes);
        Children.Add(buttons);
        Children.Add(active);
    }

    internal bool Matches(ControllerSample sample) => sample.Axes.Keys.SequenceEqual(meters.Keys);

    internal void Update(ControllerSample sample,Server.DesktopBinding[]? actions=null,string[]? slots=null)
    {
        foreach (var (name, value) in sample.Axes)
        {
            var meter = meters[name];
            meter.Bar.Value = value;
            meter.Value.Text = value.ToString("+0%;-0%;0%");
        }
        var held = new HashSet<string>(sample.Buttons);
        foreach (var (axis,value) in sample.Axes)
        {
            neutral.TryAdd(axis,value);
            if (Math.Abs(neutral[axis]-value)>.22) held.Add(axis);
        }
        var signature=string.Join(",",slots??[])+"|"+string.Join(",",held);
        if (previous!=signature)
        {
            previous=signature;
            active.Text=held.Count==0 ? "" : string.Join("   ·   ",(actions??[])
                .Where(a=>slots?.Any(slot=>a.Inputs?.GetValueOrDefault(slot) is {Length:>0} chord &&
                    chord.Split('+').All(held.Contains))==true).Select(a=>a.Label).Distinct());
        }
        buttons.Text = sample.Buttons.Count > 0 ? Appearance.Translate("Held   ·   ") + string.Join("   ", sample.Buttons) : Appearance.Translate("No buttons held");
    }
}
