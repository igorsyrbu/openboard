using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

/// <summary>
/// The New Project form: a sidebar page after the last project. It edits the model's draft and saves
/// only on Create; sliding away or Cancel drops it. The page is kept while the draft lives, so typing
/// isn't interrupted when the rest of the window redraws.
/// </summary>
public static class NewProjectPage
{
    private static FrameworkElement? page;
    private static TextBox? keyBox;
    private static TextBlock? keyHint;
    private static Button? iconButton;
    private static AppModel? owner;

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
            Update(shell);
        };
        name.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) Create(shell);
            if (e.Key == VirtualKey.Escape) model.CancelNewProject();
        };
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);

        keyBox = new TextBox { Header = "Key", MaxLength = 10, CharacterCasing = CharacterCasing.Upper }.Id("new-project-key");
        keyBox.TextChanged += (_, _) =>
        {
            if (keyBox.FocusState == FocusState.Unfocused) return;
            model.DraftKeyEdited = keyBox.Text.Length > 0;
            model.EditDraft(project => project with { Key = keyBox.Text });
            Update(shell);
        };
        keyHint = Ui.Caption("");

        iconButton = new Button { Padding = new Microsoft.UI.Xaml.Thickness(10, 6, 12, 6) }.Id("new-project-icon");
        iconButton.Click += (_, _) => model.IconEditorProjectId = AppModel.DraftId;
        var theme = Ui.Button("Choose a Theme…", () => model.ThemeEditorProjectId = AppModel.DraftId, glyph: "").Id("new-project-theme");

        var create = Ui.Button("Create Project", () => Create(shell), accent: true).Id("new-project-create");
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        var cancel = Ui.Button("Cancel", model.CancelNewProject).Id("new-project-cancel");
        cancel.HorizontalAlignment = HorizontalAlignment.Stretch;

        var column = Ui.Column(14,
            Ui.Text("New Project", 20, FontWeights.SemiBold),
            Ui.Text("Each project gets its own page, colors, and task ids.", 13, null, Ui.TextSecondary, wrap: true),
            name,
            Ui.Column(4, keyBox, keyHint),
            Ui.Row(8, iconButton, theme),
            Ui.Columns("*,8,*", create, null, cancel));
        column.Margin = new Thickness(16, 12, 16, 16);
        var scroll = Ui.Scroll(column);
        page = scroll;
        // The icon and theme popovers anchor here.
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
            keyBox.PlaceholderText = key.Length == 0 ? "KEY" : key;
        }
        keyHint.Text = $"Tasks show as {(key.Length == 0 ? "KEY" : key)}-12";
        iconButton.Content = Ui.Row(8, Parts.ProjectIcon(draft, 16), Ui.Text("Icon"));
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
