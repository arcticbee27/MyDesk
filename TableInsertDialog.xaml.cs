using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MyDesk;

public partial class TableInsertDialog : Window
{
    private const int GridSize = 6;
    private const int MinRows = 2;
    private const int MaxRows = 30;
    private const int MinCols = 1;
    private const int MaxCols = 12;

    private readonly Border[,] _cells = new Border[GridSize, GridSize];
    private bool _syncing;

    public int RowCount { get; private set; } = 3;
    public int ColumnCount { get; private set; } = 3;

    public TableInsertDialog(Window owner)
    {
        Owner = owner;
        InitializeComponent();
        BuildQuickGrid();
        UpdateGridHighlight(RowCount, ColumnCount);
        Loaded += (_, _) =>
        {
            RowsInput.Focus();
            RowsInput.SelectAll();
        };
    }

    private void BuildQuickGrid()
    {
        for (int r = 0; r < GridSize; r++)
        {
            for (int c = 0; c < GridSize; c++)
            {
                int row = r + 1;
                int col = c + 1;
                var cell = new Border
                {
                    Width = 28,
                    Height = 20,
                    Margin = new Thickness(2),
                    CornerRadius = new CornerRadius(3),
                    BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand,
                    ToolTip = Loc.Format("Str_Table_CellTooltipFormat", Math.Max(MinRows, row), col)
                };
                cell.MouseEnter += (_, _) =>
                {
                    int effectiveRows = Math.Max(MinRows, row);
                    UpdateGridHighlight(effectiveRows, col);
                    GridHint.Text = Loc.Format("Str_Table_QuickHintFormat", effectiveRows, col);
                };
                cell.MouseLeftButtonUp += (_, _) =>
                {
                    RowCount = Math.Max(MinRows, row);
                    ColumnCount = col;
                    DialogResult = true;
                };

                _cells[r, c] = cell;
                QuickGrid.Children.Add(cell);
            }
        }

        QuickGrid.MouseLeave += (_, _) =>
        {
            if (TryReadInputs(out int r, out int c))
            {
                UpdateGridHighlight(r, c);
                GridHint.Text = Loc.Format("Str_Table_QuickHintFormat", r, c);
            }
        };
    }

    private void UpdateGridHighlight(int rows, int cols)
    {
        for (int r = 0; r < GridSize; r++)
        {
            for (int c = 0; c < GridSize; c++)
            {
                bool active = r < rows && c < cols;
                Border cell = _cells[r, c];
                cell.SetResourceReference(Border.BackgroundProperty, active ? "ControlSelected" : "Panel");
                cell.SetResourceReference(Border.BorderBrushProperty, active ? "Accent" : "Divider");
            }
        }
    }

    private void DimensionInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncing || !IsLoaded)
        {
            return;
        }

        if (TryReadInputs(out int r, out int c))
        {
            ErrorText.Visibility = Visibility.Collapsed;
            UpdateGridHighlight(Math.Min(GridSize, r), Math.Min(GridSize, c));
            GridHint.Text = Loc.Format("Str_Table_CurrentHintFormat", r, c);
        }
    }

    private bool TryReadInputs(out int rows, out int cols)
    {
        rows = 0;
        cols = 0;
        return int.TryParse(RowsInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out rows) &&
               int.TryParse(ColumnsInput.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out cols) &&
               rows is >= MinRows and <= MaxRows &&
               cols is >= MinCols and <= MaxCols;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadInputs(out int rows, out int cols))
        {
            ErrorText.Text = Loc.Format("Str_Table_ValidationFormat", MinRows, MaxRows, MinCols, MaxCols);
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        _syncing = true;
        RowCount = rows;
        ColumnCount = cols;
        DialogResult = true;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
