using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

public static class NewProjectPage
{
    private static FrameworkElement? page;
    private static TextBox? keyBox;
    private static TextBlock? keyHint;
    private static Button? iconButton;
    private static AppModel? owner;
    private static Button? create;

    public static void Reset()
    {
        page = null;
        owner = null;
        keyBox = null;
        keyHint = null;
        iconButton = null;
        create = null;
    }

    public static FrameworkElement Build(MainWindow shell)
    {
        var model = shell.Model;
        if (model.ProjectDraft is not { } draft)
        {
            page = null;
            return Ui.Unavailable("", "New Project", "Each project gets its own page, colors, and task ids.",
                Ui.Button("New Project…", model.BeginNewProject, accent: true));
        }
        if (page is not null && owner == model)
        {
            Update(shell);
            return page;
        }
        owner = model;

        var name = new TextBox { Header = "Name", PlaceholderText = "Project name", Text = draft.Name }.Id("new-project-name");
        name.TextChanged += (_, _) =>
        {
            model.EditDraft(project => project with { Name = name.Text });
        };
        var isNameComposing = Ui.TrackComposition(name);
        void HandleKey(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
        {
            if (ReferenceEquals(sender, name)
                && CompositionGuard.ShouldSuppressKey(isNameComposing(), e.Key is VirtualKey.Enter or VirtualKey.Escape))
            {
                e.Handled = true;
                return;
            }
            if (e.Key is not (VirtualKey.Enter or VirtualKey.Escape) || model.OpenPresentation is not null) return;
            e.Handled = true;
            if (e.Key == VirtualKey.Escape) model.CancelNewProject();
            else if (create?.IsEnabled == true) Create(shell);
            else if (string.IsNullOrWhiteSpace(model.ProjectDraft?.Name)) name.Focus(FocusState.Keyboard);
            else keyBox?.Focus(FocusState.Keyboard);
        }
        name.KeyDown += HandleKey;
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);

        keyBox = new TextBox { Header = "Key (optional)", MaxLength = 5, CharacterCasing = CharacterCasing.Upper }.Id("new-project-key");
        keyBox.KeyDown += HandleKey;
        keyBox.TextChanged += (sender, _) =>
        {
            if (!ReferenceEquals(sender, keyBox)) return;
            model.DraftKeyEdited = !string.IsNullOrWhiteSpace(keyBox.Text);
            model.EditDraft(project => project with { Key = keyBox.Text });
        };
        keyHint = Ui.Text("", 13, null, shell.Sidebar.SecondaryInk, wrap: true).Id("new-project-key-hint");

        iconButton = new Button
        {
            Padding = new Microsoft.UI.Xaml.Thickness(10, 6, 10, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        }.Id("new-project-icon");
        iconButton.Click += (_, _) => model.IconEditorProjectId = AppModel.DraftId;
        var theme = Ui.Button("Theme", () => model.ThemeEditorProjectId = AppModel.DraftId, glyph: "").Id("new-project-theme");
        theme.HorizontalAlignment = HorizontalAlignment.Stretch;

        create = Ui.Button("Create", () => Create(shell), accent: true).Id("new-project-create");
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        var cancel = Ui.Button("Cancel", model.CancelNewProject).Id("new-project-cancel");
        cancel.HorizontalAlignment = HorizontalAlignment.Stretch;

        var column = Ui.Column(14,
            Ui.Text("New Project", 20, FontWeights.SemiBold, shell.Sidebar.PrimaryInk),
            Ui.Text("Only a name is required. You can change these settings later.", 13, null, shell.Sidebar.SecondaryInk, wrap: true),
            name,
            Ui.Column(4, keyBox, keyHint),
            Ui.Columns("*,8,*", iconButton, null, theme),
            Ui.Columns("*,8,*", create, null, cancel));
        column.Margin = new Thickness(16, 12, 16, 16);
        var scroll = Ui.Scroll(column);
        page = scroll;
        shell.Sidebar.RegisterDraftAnchors(iconButton, column);
        Update(shell);
        return page;
    }

    public static void Update(MainWindow shell)
    {
        var model = shell.Model;
        if (model.ProjectDraft is not { } draft || keyBox is null || keyHint is null || iconButton is null) return;
        var key = model.DraftKey;
        if (!model.DraftKeyEdited)
        {
            keyBox.PlaceholderText = string.IsNullOrWhiteSpace(draft.Name) ? "Automatic" : key;
        }
        var error = model.DraftKeyError;
        var named = !string.IsNullOrWhiteSpace(draft.Name);
        if (create is not null) create.IsEnabled = named && error is null;
        keyHint.Text = error ?? (!named && !model.DraftKeyEdited ? "Generated from the project name." : $"First task ID · {key}-1");
        iconButton.Content = Ui.Row(8, Parts.ProjectIcon(draft, 16, foreground: shell.Sidebar.PrimaryInk), Ui.Text("Icon", brush: shell.Sidebar.PrimaryInk));
    }

    private static void Create(MainWindow shell)
    {
        var model = shell.Model;
        if (model.ProjectDraft is not { } draft || draft.Name.Trim().Length == 0)
        {
            shell.ShowError("A project needs a name.");
            return;
        }
        if (model.CreateDraftProject()) page = null;
    }
}
