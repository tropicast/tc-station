using System.Diagnostics.CodeAnalysis;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Tropicast.Station.App.ViewModels;

namespace Tropicast.Station.App.Views.Pages;

public partial class GeneralPage : UserControl
{
    public GeneralPage() => InitializeComponent();

    // Set here, not with a DataContext binding in XAML: a hidden page is not templated yet, and such a
    // binding inside it stays unresolved until the page first shows, leaving its rows unbound (search, tests).
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Root.DataContext = DataContext is MainViewModel model ? model.Settings : null;
    }

    [ExcludeFromCodeCoverage(Justification = "Opens the OS folder dialog; saving the choice (GeneralSettingsViewModel) is tested.")]
    private async void OnChooseRecordingsFolder(object? sender, RoutedEventArgs e)
    {
        if (Root.DataContext is not GeneralSettingsViewModel settings || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }
        try
        {
            var start = await top.StorageProvider.TryGetFolderFromPathAsync(settings.RecordingsFolder);
            var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose the recordings folder", AllowMultiple = false, SuggestedStartLocation = start,
            });
            // Only a folder on this computer: a recording is written with ordinary file access.
            if (picked is [var folder] && folder.TryGetLocalPath() is { Length: > 0 } path)
            {
                await settings.ChooseRecordingsFolderAsync(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            settings.FolderError = "The folder picker could not open. Try again, or check the desktop's file chooser.";
        }
    }
}
