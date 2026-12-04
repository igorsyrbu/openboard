using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using OpenBoard.Core;

namespace OpenBoard.App;

/// <summary>
/// The application. The UI is built in code, so the app answers XAML type lookups itself with the
/// provider WinUI's controls ship (what the XAML compiler would otherwise generate).
/// </summary>
public sealed class App : Application, IXamlMetadataProvider
{
    private readonly XamlControlsXamlMetaDataProvider provider = new();
    private MainWindow? window;

    public App()
    {
        UnhandledException += (_, e) =>
        {
            e.Handled = true;
            Program.Log($"unhandled: {e.Exception}");
            window?.ShowError(e.Exception.Message);
        };
    }

    public IXamlType GetXamlType(Type type) => provider.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => provider.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => provider.GetXmlnsDefinitions();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        var launch = Program.Launch;
        var settings = launch.LoadSettings();
        Accent.Apply(Resources, settings);
        ProjectStore store;
        try
        {
            if (!launch.IsTest) ProjectStore.AdoptPreviousData(launch.StorePath);
            store = ProjectStore.Open(launch.StorePath);
            if (launch.Seed) SeedData.FillIfEmpty(store);
        }
        catch (Exception error) when (error is CoreException or DllNotFoundException or InvalidOperationException)
        {
            Program.Log($"store failed: {error}");
            var failed = new Window { Title = "OpenBoard" };
            failed.Content = Ui.Unavailable("", "Your data could not be opened.", $"{error.Message}\n\n{launch.StorePath}");
            failed.Activate();
            return;
        }
        var model = new AppModel(store, launch.StorePath, settings);
        window = new MainWindow(model, launch);
        window.Activate();
        Program.Log("window shown");
    }
}
