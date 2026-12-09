using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

public static class NewProjectPage
{
    private static FrameworkElement? page;
    private static TextBox? nameBox;
    private static TextBox? keyBox;
    private static TextBlock? keyHint;
    private static Button? iconButton;
    private static ContentControl? hero;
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

        nameBox = new TextBox { PlaceholderText = "Project name", Text = draft.Name }.Id("new-project-name");
        nameBox.TextChanged += (_, _) =>
        {
            model.EditDraft(project => project with { Name = nameBox.Text });
            Update(shell);
        };
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) Create(shell);
            if (e.Key == VirtualKey.Escape) model.CancelNewProject();
        };
        nameBox.Loaded += (_, _) => nameBox.Focus(FocusState.Programmatic);
        Capsule(nameBox);

        keyBox = new TextBox { MaxLength = 10, CharacterCasing = CharacterCasing.Upper }.Id("new-project-key");
        keyBox.TextChanged += (_, _) =>
        {
            if (keyBox.FocusState == FocusState.Unfocused) return;
            model.DraftKeyEdited = keyBox.Text.Length > 0;
            model.EditDraft(project => project with { Key = keyBox.Text });
            Update(shell);
        };
        Capsule(keyBox);
        keyHint = Ui.Caption("", shell.Sidebar.SecondaryInk);
        keyHint.Margin = new Thickness(40, 0, 0, 0);

        hero = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
        iconButton = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(16),
            VerticalAlignment = VerticalAlignment.Center,
        }.Id("new-project-icon");
        iconButton.Click += (_, _) => model.IconEditorProjectId = AppModel.DraftId;
        var theme = Ui.Button("Choose a Theme…", () => model.ThemeEditorProjectId = AppModel.DraftId, glyph: "").Id("new-project-theme");
        theme.HorizontalAlignment = HorizontalAlignment.Stretch;
        theme.HorizontalContentAlignment = HorizontalAlignment.Center;

        var create = Ui.Button("Create Project", () => Create(shell), accent: true).Id("new-project-create");
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        var cancel = Ui.Button("Cancel", model.CancelNewProject).Id("new-project-cancel");
        cancel.HorizontalAlignment = HorizontalAlignment.Center;

        var title = Ui.Text("New Project", 20, FontWeights.SemiBold, shell.Sidebar.PrimaryInk);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        title.TextAlignment = TextAlignment.Center;
        var caption = Ui.Text("Each project gets its own page, colors, and task ids.", 13, null, shell.Sidebar.SecondaryInk, wrap: true);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        caption.TextAlignment = TextAlignment.Center;

        var keyLabel = Ui.Text("Key", 13, null, shell.Sidebar.SecondaryInk);
        keyLabel.Width = 32;
        keyLabel.VerticalAlignment = VerticalAlignment.Center;
        var column = Ui.Column(12,
            hero,
            Ui.Column(4, title, caption),
            Ui.Columns("auto,*", iconButton.Margin(0, 0, 8, 0), nameBox),
            Ui.Column(4, Ui.Columns("auto,*", keyLabel, keyBox), keyHint),
            theme,
            create,
            cancel);
        column.Margin = new Thickness(16, 4, 16, 16);
        var scroll = Ui.Scroll(column);
        page = scroll;
        shell.Sidebar.RegisterDraftAnchors(iconButton, column);
        Update(shell);
        return page;
    }

    public static void Update(MainWindow shell)
    {
        var model = shell.Model;
        if (model.ProjectDraft is not { } draft || keyBox is null || keyHint is null || iconButton is null || hero is null || nameBox is null) return;
        var key = model.DraftKey;
        if (!model.DraftKeyEdited)
        {
            keyBox.PlaceholderText = key.Length == 0 ? "KEY" : key;
        }
        keyHint.Text = $"Tasks show as {(key.Length == 0 ? "KEY" : key)}-1";
        var ink = shell.Sidebar.PrimaryInk;
        iconButton.Content = Parts.ProjectIcon(draft, 14, foreground: ink);
        hero.Content = Parts.ProjectIcon(draft, 44, foreground: ink);
        var field = shell.Backdrop.SidebarIsDark()
            ? Ui.Solid(Ui.Argb(0x33, 0xFF, 0xFF, 0xFF))
            : Ui.Solid(Ui.Argb(0x66, 0xFF, 0xFF, 0xFF));
        nameBox.Background = field;
        keyBox.Background = field;
        nameBox.Foreground = ink;
        keyBox.Foreground = ink;
        nameBox.BorderBrush = Ui.Transparent;
        keyBox.BorderBrush = Ui.Transparent;
    }

    private static void Capsule(TextBox box)
    {
        box.Height = 32;
        box.CornerRadius = new CornerRadius(16);
        box.Padding = new Thickness(12, 0, 12, 0);
        box.BorderThickness = new Thickness(0);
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
