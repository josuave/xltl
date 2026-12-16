using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace NotesApp;

public partial class MainWindow : Window
{
    /// <summary>Where Save writes the note. The tests read it back with <c>Sandbox.Files</c>.</summary>
    public static readonly string NotePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotesApp", "note.txt");

    public MainWindow() => InitializeComponent();

    private void Note_Changed(object sender, TextChangedEventArgs e)
    {
        SaveButton.IsEnabled = NoteBox.Text.Length > 0;
        StatusText.Text = "";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(NotePath)!);
        File.WriteAllText(NotePath, NoteBox.Text);
        StatusText.Text = "Saved";
    }

    private void Wrap_Changed(object sender, RoutedEventArgs e) =>
        NoteBox.TextWrapping = WrapCheckBox.IsChecked == true ? TextWrapping.Wrap : TextWrapping.NoWrap;
}
