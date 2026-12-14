using System.Windows;

namespace MyDesk;

internal sealed record LibraryDestination(string Name, string Path);

public partial class LibraryDialog : Window
{
    internal string? Value { get; private set; }

    internal LibraryDialog(Window owner, string title, string prompt, string current = "")
        : this(owner, title, prompt)
    {
        FolderInput.Visibility = Visibility.Collapsed;
        NameInput.Text = current;
        Loaded += (_, _) =>
        {
            NameInput.Focus();
            NameInput.SelectAll();
        };
    }

    internal LibraryDialog(Window owner, string title, string prompt, IReadOnlyList<LibraryDestination> destinations)
        : this(owner, title, prompt)
    {
        NameInput.Visibility = Visibility.Collapsed;
        FolderInput.ItemsSource = destinations;
        FolderInput.SelectedIndex = 0;
        Loaded += (_, _) => FolderInput.Focus();
    }

    private LibraryDialog(Window owner, string title, string prompt)
    {
        InitializeComponent();
        Owner = owner;
        Title = title;
        Prompt.Text = prompt;
    }

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (NameInput.IsVisible)
        {
            Value = NameInput.Text.Trim();
            if (string.IsNullOrEmpty(Value))
            {
                NameInput.Focus();
                return;
            }
        }
        else
        {
            Value = FolderInput.SelectedValue as string;
            if (Value is null)
            {
                FolderInput.Focus();
                return;
            }
        }

        DialogResult = true;
    }
}
