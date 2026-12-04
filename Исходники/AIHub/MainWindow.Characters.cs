using System.Windows;
using AIHub.Controls.Characters;

namespace AIHub;

public partial class MainWindow
{
    private void CharacterLibraryButton_Click(object sender, RoutedEventArgs e) => OpenCharacterLibrary();

    private void OpenCharacterLibrary() => new CharacterLibraryWindow(L) { Owner = this }.ShowDialog();
}
