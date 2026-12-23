using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace DeskShell;

public partial class BarOrderEditor : UserControl
{
    internal sealed record Item(object Key, string Label);
    sealed record DraggedItem(BarOrderEditor Editor, Item Item);

    readonly ObservableCollection<Item> _order = new();
    Item[]? _choices;
    int _fixedCount;
    Item? _dragItem;
    Point _dragStart;

    public BarOrderEditor()
    {
        InitializeComponent();
        OrderList.ItemsSource = _order;
    }

    internal bool IsEdited { get; private set; }
    internal IEnumerable<object> Keys => _order.Select(item => item.Key);

    internal void Configure(string heading, string description, IEnumerable<Item> order,
        Item[]? choices = null, int fixedCount = 0)
    {
        Heading.Text = heading;
        Description.Text = description;
        _choices = choices;
        _fixedCount = fixedCount;
        Remove.Visibility = AddRow.Visibility = choices == null ? Visibility.Collapsed : Visibility.Visible;
        SetItems(order);
        IsEdited = false;
    }

    internal void SetItems(IEnumerable<Item> order)
    {
        var selectedKey = (OrderList.SelectedItem as Item)?.Key;
        _order.Clear();
        foreach (var item in order) _order.Add(item);
        OrderList.SelectedItem = _order.FirstOrDefault(item => Equals(item.Key, selectedKey)) ?? _order.FirstOrDefault();
        UpdateControls();
    }

    internal void MarkSaved() => IsEdited = false;

    void UpdateControls()
    {
        if (MoveUp == null) return;
        var index = OrderList.SelectedIndex;
        MoveUp.IsEnabled = CanMove(index, index - 1);
        MoveDown.IsEnabled = CanMove(index, index + 1);
        Remove.IsEnabled = index >= _fixedCount && _order.Count > 1;
        var hidden = _choices?.Where(choice => !_order.Any(item => Equals(item.Key, choice.Key))).ToArray();
        AvailableList.ItemsSource = hidden;
        AvailableList.SelectedIndex = 0;
        AddRow.Visibility = hidden is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        EmptyList.Visibility = _order.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    bool CanMove(int from, int to) =>
        from >= _fixedCount && from < _order.Count && to >= _fixedCount && to < _order.Count && from != to;

    void Move(int from, int to)
    {
        if (!CanMove(from, to)) return;
        var item = _order[from];
        _order.Move(from, to);
        Select(item);
    }

    void Select(Item item)
    {
        IsEdited = true;
        OrderList.SelectedItem = item;
        OrderList.ScrollIntoView(item);
        UpdateControls();
    }

    void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateControls();
    void MoveUp_Click(object sender, RoutedEventArgs e) => Move(OrderList.SelectedIndex, OrderList.SelectedIndex - 1);
    void MoveDown_Click(object sender, RoutedEventArgs e) => Move(OrderList.SelectedIndex, OrderList.SelectedIndex + 1);

    void Remove_Click(object sender, RoutedEventArgs e)
    {
        var index = OrderList.SelectedIndex;
        if (!Remove.IsEnabled) return;
        _order.RemoveAt(index);
        Select(_order[Math.Min(index, _order.Count - 1)]);
    }

    void Add_Click(object sender, RoutedEventArgs e)
    {
        if (AvailableList.SelectedItem is not Item item) return;
        _order.Add(item);
        Select(item);
    }

    void OrderKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Alt || e.SystemKey is not (Key.Up or Key.Down)) return;
        Move(OrderList.SelectedIndex, OrderList.SelectedIndex + (e.SystemKey == Key.Up ? -1 : 1));
        e.Handled = true;
    }

    Item? ItemAt(object source) => source is DependencyObject element &&
        ItemsControl.ContainerFromElement(OrderList, element) is ListBoxItem { Content: Item item } ? item : null;

    void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        _dragItem = ItemAt(e.OriginalSource);
        _dragStart = e.GetPosition(OrderList);
    }

    void EndDrag(object sender, MouseButtonEventArgs e) => _dragItem = null;

    void DragItem(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragItem == null || _order.IndexOf(_dragItem) < _fixedCount) return;
        var offset = e.GetPosition(OrderList) - _dragStart;
        if (Math.Abs(offset.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(offset.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var item = _dragItem;
        _dragItem = null;
        DragDrop.DoDragDrop(OrderList, new DataObject(typeof(DraggedItem), new DraggedItem(this, item)), DragDropEffects.Move);
    }

    bool DropIndices(DragEventArgs e, out int from, out int to)
    {
        from = e.Data.GetData(typeof(DraggedItem)) is DraggedItem moving && moving.Editor == this ? _order.IndexOf(moving.Item) : -1;
        to = ItemAt(e.OriginalSource) is Item target ? _order.IndexOf(target) : -1;
        return CanMove(from, to);
    }

    void DragOverItem(object sender, DragEventArgs e)
    {
        e.Effects = DropIndices(e, out _, out _) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    void DropItem(object sender, DragEventArgs e)
    {
        if (DropIndices(e, out var from, out var to)) Move(from, to);
        e.Handled = true;
    }
}
