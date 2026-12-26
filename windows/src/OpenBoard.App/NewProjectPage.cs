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

    private static string? pageLanguage;

    public static FrameworkElement Build(MainWindow shell)
    {
        var model = shell.Model;
        if (model.ProjectDraft is not { } draft)
        {
            page = null;
            return Ui.Unavailable("", L10n.Get("NewProject_Title"), L10n.Get("NewProject_Subtitle"),
                Ui.Button(L10n.Get("Cmd_NewProject"), model.BeginNewProject, accent: true));
        }
        if (page is not null && owner == model && pageLanguage == L10n.CurrentTag)
        {
            Update(shell);
            return page;
        }
        owner = model;
        pageLanguage = L10n.CurrentTag;

        var name = new TextBox { Header = L10n.Get("Common_Name"), PlaceholderText = L10n.Get("NewProject_NamePlaceholder"), Text = draft.Name }.Id("new-project-name");
        name.TextChanged += (_, _) =>
        {
            model.EditDraft(project => project with { Name = name.Text });
            Update(shell);
        };
        var isNameComposing = Ui.TrackComposition(name);
        name.KeyDown += (_, e) =>
        {
            // Enter and Escape belong to the input method until its text is in.
            if (CompositionGuard.ShouldSuppressKey(isNameComposing(), e.Key is VirtualKey.Enter or VirtualKey.Escape))
            {
                e.Handled = true;
                return;
            }
            if (isNameComposing()) return;
            if (e.Key == VirtualKey.Enter) Create(shell);
            if (e.Key == VirtualKey.Escape) model.CancelNewProject();
        };
        name.Loaded += (_, _) => name.Focus(FocusState.Programmatic);

        var keyLabel = Ui.Text(L10n.Get("NewProject_KeyHeader"), 14, null, shell.Sidebar.PrimaryInk);
        keyBox = new TextBox
        {
            MaxLength = 10,
            CharacterCasing = CharacterCasing.Upper,
            FlowDirection = FlowDirection.LeftToRight,
            Text = model.DraftKeyEdited ? draft.Key : "",
        }.Id("new-project-key");
        keyBox.TextChanged += (_, _) =>
        {
            if (keyBox.FocusState == FocusState.Unfocused) return;
            model.DraftKeyEdited = keyBox.Text.Length > 0;
            model.EditDraft(project => project with { Key = keyBox.Text });
            Update(shell);
        };
        keyHint = Ui.Caption("", shell.Sidebar.SecondaryInk);

        iconButton = new Button { Padding = new Microsoft.UI.Xaml.Thickness(10, 6, 12, 6), HorizontalAlignment = HorizontalAlignment.Stretch }.Id("new-project-icon");
        iconButton.Click += (_, _) => model.IconEditorProjectId = AppModel.DraftId;
        var theme = Ui.Button(L10n.Get("NewProject_Theme"), () => model.ThemeEditorProjectId = AppModel.DraftId, glyph: "").Id("new-project-theme");
        theme.HorizontalAlignment = HorizontalAlignment.Stretch;

        var create = Ui.Button(L10n.Get("NewProject_Create"), () => Create(shell), accent: true).Id("new-project-create");
        create.HorizontalAlignment = HorizontalAlignment.Stretch;
        var cancel = Ui.Button(L10n.Get("Common_Cancel"), model.CancelNewProject).Id("new-project-cancel");
        cancel.HorizontalAlignment = HorizontalAlignment.Stretch;

        var column = Ui.Column(14,
            Ui.Text(L10n.Get("NewProject_Title"), 20, FontWeights.SemiBold, shell.Sidebar.PrimaryInk),
            Ui.Text(L10n.Get("NewProject_Subtitle"), 13, null, shell.Sidebar.SecondaryInk, wrap: true),
            name,
            Ui.Column(4, keyLabel, keyBox, keyHint),
            Ui.Column(8, iconButton, theme),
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
            keyBox.PlaceholderText = key.Length == 0 ? L10n.Get("NewProject_KeyPlaceholder") : key;
        }
        var sampleKey = key.Length == 0 ? "KEY" : key;
        keyHint.Text = L10n.Format("NewProject_KeyHint", L10n.Ltr($"{sampleKey}-12"));
        iconButton.Content = Ui.Row(8, Parts.ProjectIcon(draft, 16, foreground: shell.Sidebar.PrimaryInk), Ui.Text(L10n.Get("NewProject_Icon"), brush: shell.Sidebar.PrimaryInk));
    }

    private static void Create(MainWindow shell)
    {
        var model = shell.Model;
        if (model.ProjectDraft is not { } draft || draft.Name.Trim().Length == 0)
        {
            shell.ShowError(L10n.Get("Common_ProjectNeedsName"));
            return;
        }
        if (model.CreateDraftProject()) page = null;
    }
}
