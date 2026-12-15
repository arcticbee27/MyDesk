using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MyDesk;

public partial class MarkdownOutlinePane : UserControl
{
    private static readonly Geometry ExpandedChevron = Geometry.Parse("M 1,2.5 L 4,5.5 L 7,2.5");
    private static readonly Geometry CollapsedChevron = Geometry.Parse("M 2.5,1 L 5.5,4 L 2.5,7");

    internal sealed class OutlineRowViewModel : INotifyPropertyChanged
    {
        public MarkdownOutlineNode Node { get; }
        public string Title => Node.Title;
        public Thickness IndentMargin => new(Node.Depth * 14, 0, 0, 0);
        public Visibility ChevronVisibility => Node.HasChildren ? Visibility.Visible : Visibility.Hidden;
        public Geometry ChevronGeometry => Node.IsExpanded ? ExpandedChevron : CollapsedChevron;
        public double FontSize => Node.Level switch { 1 => 14, 2 => 13.5, _ => 13 };
        public FontWeight FontWeight => Node.Level switch
        {
            1 => FontWeights.SemiBold,
            2 => FontWeights.Medium,
            _ => FontWeights.Normal
        };

        private bool _isActive;
        public bool IsActive
        {
            get => _isActive;
            set
            {
                if (_isActive == value)
                {
                    return;
                }
                _isActive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public OutlineRowViewModel(MarkdownOutlineNode node, bool isActive)
        {
            Node = node;
            _isActive = isActive;
        }
    }

    private IReadOnlyList<MarkdownOutlineItem> _items = [];
    private List<MarkdownOutlineNode> _roots = [];
    private List<OutlineRowViewModel> _rows = [];
    private readonly HashSet<string> _collapsedKeys = new(StringComparer.Ordinal);
    private string? _activeKey;

    internal event Action<MarkdownOutlineNode>? HeadingSelected;
    internal event EventHandler? CollapsedStateChanged;
    internal event EventHandler? CloseRequested;

    public MarkdownOutlinePane()
    {
        InitializeComponent();
    }

    internal IReadOnlyCollection<string> CollapsedKeys => _collapsedKeys;

    internal void SetFloatingMode(bool floating)
    {
        FloatingCloseButton.Visibility = floating ? Visibility.Visible : Visibility.Collapsed;
        OuterChrome.BorderThickness = floating ? new Thickness(0) : new Thickness(1);
    }

    internal void LoadCollapsedKeys(IEnumerable<string>? keys)
    {
        _collapsedKeys.Clear();
        if (keys is not null)
        {
            foreach (string key in keys)
            {
                if (!string.IsNullOrEmpty(key))
                {
                    _collapsedKeys.Add(key);
                }
            }
        }
        RebuildTreeAndRows();
    }

    internal void UpdateHeadings(IReadOnlyList<MarkdownOutlineItem> items)
    {
        _items = items;
        // Prune stale collapsed keys that no longer exist in the current document only when non-empty.
        if (items.Count > 0 && _collapsedKeys.Count > 0)
        {
            var valid = items.Select(i => i.Key).ToHashSet(StringComparer.Ordinal);
            _collapsedKeys.RemoveWhere(k => !valid.Contains(k));
        }

        RebuildTreeAndRows();
    }

    internal void SetActiveHeading(string? key, bool scrollIntoView = true)
    {
        if (string.Equals(_activeKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _activeKey = key;
        string? effectiveVisibleKey = ResolveVisibleHighlightKey(key);
        OutlineRowViewModel? activeRow = null;

        foreach (var row in _rows)
        {
            bool active = effectiveVisibleKey is not null &&
                string.Equals(row.Node.Key, effectiveVisibleKey, StringComparison.Ordinal);
            row.IsActive = active;
            if (active)
            {
                activeRow = row;
            }
        }

        if (scrollIntoView && activeRow is not null && OutlineList.IsVisible)
        {
            OutlineList.ScrollIntoView(activeRow);
        }
    }

    internal void ExpandAll()
    {
        if (_collapsedKeys.Count == 0)
        {
            return;
        }

        _collapsedKeys.Clear();
        RebuildTreeAndRows();
        CollapsedStateChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void CollapseAll()
    {
        bool changed = false;
        void Walk(IEnumerable<MarkdownOutlineNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node.HasChildren)
                {
                    if (_collapsedKeys.Add(node.Key))
                    {
                        changed = true;
                    }
                    Walk(node.Children);
                }
            }
        }

        Walk(_roots);
        if (changed)
        {
            RebuildTreeAndRows();
            CollapsedStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RebuildTreeAndRows()
    {
        _roots = MarkdownOutline.BuildTree(_items, _collapsedKeys);
        var visibleNodes = MarkdownOutline.FlattenVisible(_roots);
        string? effectiveVisibleKey = ResolveVisibleHighlightKey(_activeKey);

        _rows = visibleNodes
            .Select(n => new OutlineRowViewModel(n, effectiveVisibleKey is not null &&
                string.Equals(n.Key, effectiveVisibleKey, StringComparison.Ordinal)))
            .ToList();

        bool hasHeadings = _items.Count > 0;
        EmptyStateText.Visibility = hasHeadings ? Visibility.Collapsed : Visibility.Visible;
        OutlineList.Visibility = hasHeadings ? Visibility.Visible : Visibility.Collapsed;
        ExpandAllButton.IsEnabled = hasHeadings && _rows.Count < _items.Count;
        CollapseAllButton.IsEnabled = hasHeadings && _roots.Any(AnyHasChildren);
        OutlineList.ItemsSource = _rows;
    }

    private static bool AnyHasChildren(MarkdownOutlineNode node) =>
        node.HasChildren || node.Children.Any(AnyHasChildren);

    /// <summary>
    /// If the active heading is inside a collapsed branch, highlight its nearest visible ancestor
    /// without forcing the user's collapsed folder open.
    /// </summary>
    private string? ResolveVisibleHighlightKey(string? targetKey)
    {
        if (string.IsNullOrEmpty(targetKey))
        {
            return null;
        }

        string? Find(IReadOnlyList<MarkdownOutlineNode> nodes, string? nearestVisibleAncestor)
        {
            foreach (var node in nodes)
            {
                if (string.Equals(node.Key, targetKey, StringComparison.Ordinal))
                {
                    return nearestVisibleAncestor ?? node.Key;
                }

                if (node.HasChildren)
                {
                    string? nextAncestor = nearestVisibleAncestor ?? (!node.IsExpanded ? node.Key : null);
                    string? found = Find(node.Children, nextAncestor);
                    if (found is not null)
                    {
                        return found;
                    }
                }
            }

            return null;
        }

        return Find(_roots, null);
    }

    private void Row_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: OutlineRowViewModel row })
        {
            e.Handled = true;
            SetActiveHeading(row.Node.Key, scrollIntoView: false);
            HeadingSelected?.Invoke(row.Node);
        }
    }

    private void ToggleNodeExpand_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { Tag: MarkdownOutlineNode node } && node.HasChildren)
        {
            if (node.IsExpanded)
            {
                _collapsedKeys.Add(node.Key);
            }
            else
            {
                _collapsedKeys.Remove(node.Key);
            }

            RebuildTreeAndRows();
            CollapsedStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ExpandAll_Click(object sender, RoutedEventArgs e) => ExpandAll();

    private void CollapseAll_Click(object sender, RoutedEventArgs e) => CollapseAll();

    private void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);
}
