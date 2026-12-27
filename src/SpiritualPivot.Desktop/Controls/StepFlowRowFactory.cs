using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Material.Icons;
using Material.Icons.Avalonia;
using SpiritualPivot.Desktop.ViewModels.Steps;
using SpiritualPivot.Kernel.Steps;

namespace SpiritualPivot.Desktop.Controls;

/// <summary>单行流程节点上的拖拽落点指示引用。</summary>
internal sealed record FlowRowHandles(
    StepRow Row,
    Border TopLine,
    Border BottomLine,
    Border InsideLine,
    IReadOnlyDictionary<LoopEdit, Border> ClosingLines);

/// <summary>构建工业新野兽派流程终端、节点卡片、循环框与成对竖线。</summary>
internal static class StepFlowRowFactory
{
    internal const double LaneWidth = 92;
    private const double RailStep = 18;
    private static readonly IBrush UnknownBg = new SolidColorBrush(Color.Parse("#F3D9D6"));
    private static readonly IBrush Danger = new SolidColorBrush(Color.Parse("#C81E1E"));

    /// <summary>流程列占剩余宽度，成对竖线列与表头共用列宽。</summary>
    public static Grid CreateGrid(int lanes)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new(GridLength.Star) { MinWidth = 340 });
        for (var lane = 0; lane < lanes; lane++)
            grid.ColumnDefinitions.Add(new(GridLength.Auto) { SharedSizeGroup = $"lane{lane}", MinWidth = LaneWidth });
        return grid;
    }

    public static Grid CreateHeader(IReadOnlyList<FlowLane> lanes)
    {
        var grid = CreateGrid(lanes.Count);
        Place(grid, CreateTitle("流程"), 0);
        for (var index = 0; index < lanes.Count; index++)
        {
            var title = CreateTitle(lanes[index].Name);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            Place(grid, title, index + 1);
        }
        return grid;
    }

    public static Border CreateRow(StepRow row)
    {
        var grid = CreateGrid(row.Cells.Count);
        var (flow, handles) = CreateFlowCell(row);
        Place(grid, flow, 0);
        for (var index = 0; index < row.Cells.Count; index++) Place(grid, CreateLane(row, row.Cells[index]), index + 1);

        var partner = new Border { BorderBrush = BrutalTheme.Signal, BorderThickness = new(0, 2), IsHitTestVisible = false };
        partner.Bind(Visual.IsVisibleProperty, new Binding(nameof(StepRow.IsPartner)));
        var root = new Border { Classes = { "stepRow" }, Tag = handles, Child = new Panel { Children = { partner, grid } } };
        root.BindClass("marked", new Binding(nameof(StepRow.IsMarked)), null!);
        if (row.Item is LoopEdit) root.Classes.Add("loop");
        return root;
    }

    private static (Control Cell, FlowRowHandles Handles) CreateFlowCell(StepRow row)
    {
        var topLine = CreateDropLine(new(0, 0, 12, 0));
        var bottomLine = CreateDropLine(new(0, 0, 12, 0));
        var insideLine = CreateDropLine(new(RailStep, 2, 12, 0));
        var railCount = row.Item is LoopEdit ? Math.Max(0, row.Depth - 1) : row.Depth;

        var spine = new Rectangle { Width = 2, Fill = BrutalTheme.Ink, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(24, 0, 0, 0), IsHitTestVisible = false };
        var card = row.Item is StepEdit step ? CreateStepCard(row, step) : CreateLoopCard((LoopEdit)row.Item);
        var cardStack = new StackPanel { Children = { topLine, card, row.Item is LoopEdit ? insideLine : bottomLine } };
        var main = new Grid { ColumnDefinitions = new("Auto,*") };
        if (railCount > 0) main.Children.Add(CreateRails(railCount));
        var body = new Panel { Children = { spine, cardStack } };
        Place(main, body, 1);

        var closingLines = new Dictionary<LoopEdit, Border>();
        if (row.ClosingLoops.Count == 0) return (main, new(row, topLine, bottomLine, insideLine, closingLines));
        var wrapper = new StackPanel { Children = { main } };
        for (var i = 0; i < row.ClosingLoops.Count; i++)
            wrapper.Children.Add(CreateClosingBar(row.ClosingLoops[i], Math.Max(0, row.Depth - 1 - i), closingLines));
        return (wrapper, new(row, topLine, bottomLine, insideLine, closingLines));
    }

    private static Border CreateStepCard(StepRow row, StepEdit step)
    {
        var number = new Border
        {
            Background = BrutalTheme.Bone, BorderBrush = BrutalTheme.Ink, BorderThickness = new(1.5),
            Padding = new(6, 1), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = row.Number, FontFamily = BrutalTheme.MonoFont, FontWeight = FontWeight.Bold, FontSize = 12 }
        };
        var hasInline = step.IsTiming || step.IsPlc;
        var grid = new Grid { ColumnDefinitions = new(hasInline ? "Auto,Auto,Auto,Auto,*" : "Auto,Auto,Auto,*"), ColumnSpacing = 8 };
        Place(grid, CreateHandle(), 0);
        Place(grid, number, 1);
        Place(grid, CreateTag(step), 2);
        if (step.IsTiming)
        {
            Place(grid, CreateDelayEditor(step), 3);
            Place(grid, CreateProblemText(), 4);
        }
        else if (step.IsPlc)
        {
            Place(grid, CreateContactorPicker(step), 3);
            Place(grid, CreateProblemText(), 4);
        }
        else Place(grid, CreateProblemText(), 3);
        if (!step.IsHold) return new Border { Classes = { "flowCard" }, Child = grid };

        grid.Margin = new(10, 6);
        var accent = new Border { Width = 6, Background = BrutalTheme.Signal, BorderBrush = BrutalTheme.Ink, BorderThickness = new(0, 0, 2, 0) };
        var layout = new Grid { ColumnDefinitions = new("Auto,*") };
        Place(layout, accent, 0);
        Place(layout, grid, 1);
        return new Border { Classes = { "flowCard" }, Padding = new(0), Child = layout };
    }

    private static StackPanel CreateDelayEditor(StepEdit step)
    {
        var box = new TextBox { DataContext = step, Classes = { "number" }, Width = 68, VerticalAlignment = VerticalAlignment.Center };
        box.Bind(TextBox.TextProperty, new Binding(nameof(StepEdit.DelayText)) { Mode = BindingMode.TwoWay });
        box.BindClass("invalid", new Binding(nameof(StepEdit.IsDelayInvalid)), null!);
        AutomationProperties.SetName(box, "延时时长");

        var unit = new ComboBox { DataContext = step, Classes = { "paramChoice" }, Width = 72, VerticalAlignment = VerticalAlignment.Center };
        unit.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(StepEdit.DelayUnitLabels)));
        unit.Bind(Avalonia.Controls.Primitives.SelectingItemsControl.SelectedIndexProperty,
            new Binding(nameof(StepEdit.DelayUnitIndex)) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(unit, "延时单位");

        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { box, unit } };
    }

    private static ComboBox CreateContactorPicker(StepEdit step)
    {
        var picker = new ComboBox { DataContext = step, Classes = { "paramChoice" }, Width = 128, VerticalAlignment = VerticalAlignment.Center };
        picker.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(StepEdit.ContactorLabels)));
        picker.Bind(Avalonia.Controls.Primitives.SelectingItemsControl.SelectedIndexProperty,
            new Binding(nameof(StepEdit.ContactorIndex)) { Mode = BindingMode.TwoWay });
        AutomationProperties.SetName(picker, "接触器类型");
        return picker;
    }

    private static Border CreateLoopCard(LoopEdit loop)
    {
        var count = new TextBox { DataContext = loop, Classes = { "number" }, Width = 60, VerticalAlignment = VerticalAlignment.Center };
        count.Bind(TextBox.TextProperty, new Binding(nameof(LoopEdit.CountText)) { Mode = BindingMode.TwoWay });
        count.BindClass("invalid", new Binding(nameof(LoopEdit.IsInvalid)), null!);
        AutomationProperties.SetName(count, "循环次数");

        var icon = new MaterialIcon { Kind = MaterialIconKind.Repeat, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center,
            Children = { CreateHandle(), icon, CreateBold("循环"), count, CreateBold("次") }
        };
        var content = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 10, Margin = new(8, 4) };
        Place(content, header, 0);
        Place(content, CreateProblemText(), 1);

        var accent = new Border { Width = 6, Background = BrutalTheme.Acid, BorderBrush = BrutalTheme.Ink, BorderThickness = new(0, 0, 2, 0) };
        var layout = new Grid { ColumnDefinitions = new("Auto,*") };
        Place(layout, accent, 0);
        Place(layout, content, 1);
        return new Border { Classes = { "flowLoopCard" }, Child = layout };
    }

    private static Border CreateClosingBar(LoopEdit loop, int depth, Dictionary<LoopEdit, Border> lines)
    {
        var line = CreateDropLine(new(0, 2, 12, 0));
        lines[loop] = line;
        var footer = new Border
        {
            BorderBrush = BrutalTheme.Ink, BorderThickness = new(3, 0, 0, 2.5), Height = 8,
            Margin = new(15, 0, 12, 0)
        };
        var bar = new Grid { ColumnDefinitions = new("Auto,*") };
        if (depth > 0) bar.Children.Add(CreateRails(depth));
        Place(bar, new StackPanel { Children = { footer, line } }, 1);
        return new Border { Classes = { "loopClose" }, Tag = loop, Background = Brushes.Transparent, Child = bar };
    }

    private static StackPanel CreateRails(int count)
    {
        var rails = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < count; i++)
            rails.Children.Add(new Rectangle { Width = 3, Fill = BrutalTheme.Ink, Margin = new(15, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch });
        return rails;
    }

    private static Border CreateTag(StepEdit step)
    {
        var isStart = step.IsPair && !step.IsEnd;
        var name = new TextBlock
        {
            Text = step.DisplayName, FontWeight = FontWeight.ExtraBold,
            Foreground = isStart ? BrutalTheme.White : BrutalTheme.Ink
        };
        var background = step.IsUnknown ? UnknownBg
            : step.IsHold ? BrutalTheme.Acid
            : isStart ? BrutalTheme.Ink
            : step.IsPair ? BrutalTheme.White : BrutalTheme.Bone;
        Control content = step.IsTiming || step.IsHold
            ? new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new MaterialIcon
                    {
                        Kind = step.IsHold ? MaterialIconKind.PlayPause : MaterialIconKind.TimerOutline,
                        Width = 14, Height = 14, Foreground = BrutalTheme.Ink, VerticalAlignment = VerticalAlignment.Center
                    },
                    name
                }
            }
            : name;
        return new Border
        {
            BorderBrush = step.IsUnknown ? Danger : BrutalTheme.Ink,
            BorderThickness = new(2), Padding = new(10, 1), VerticalAlignment = VerticalAlignment.Center,
            Background = background, Child = content
        };
    }

    private static StepLaneView CreateLane(StepRow row, LaneCell cell)
    {
        var lane = new StepLaneView { DataContext = cell, VerticalAlignment = VerticalAlignment.Stretch };
        lane.Bind(StepLaneView.ShapeProperty, new Binding(nameof(LaneCell.Shape)));
        lane.Bind(StepLaneView.IsLinkedProperty, new Binding(nameof(LaneCell.IsLinked)));
        lane.Bind(StepLaneView.IsMarkedProperty, new Binding(nameof(StepRow.IsMarked)) { Source = row });
        return lane;
    }

    private static TextBlock CreateProblemText()
    {
        var text = new TextBlock { Classes = { "problem" }, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        text.Bind(TextBlock.TextProperty, new Binding(nameof(StepRow.Problem)));
        return text;
    }

    private static MaterialIcon CreateHandle() =>
        new() { Kind = MaterialIconKind.DragVertical, Width = 16, Height = 16, Foreground = BrutalTheme.Ink, VerticalAlignment = VerticalAlignment.Center };

    internal static Border CreateDropLine(Thickness margin) =>
        new() { Height = 3, Background = BrutalTheme.Signal, Margin = margin, IsVisible = false, IsHitTestVisible = false };

    private static TextBlock CreateTitle(string text) =>
        new() { Text = text, Foreground = BrutalTheme.White, FontWeight = FontWeight.Bold, FontSize = 13, Margin = new(12, 7) };

    private static TextBlock CreateBold(string text) =>
        new() { Text = text, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };

    private static void Place(Grid grid, Control child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }
}
