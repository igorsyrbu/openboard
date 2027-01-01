using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class AttachmentTests
{
    private static (Project Project, TaskItem Task) CreateTask(ProjectStore store, string title = "Attach files")
    {
        var project = store.CreateProject("Files");
        var todo = store.Lanes(project.Id).First(lane => lane.Status == TaskStatus.Todo);
        var task = store.CreateTask(todo.Id, title, false);
        return (project, task);
    }

    [Fact]
    public void AttachmentsRoundTripAddListPathHistoryMissingAndRemove()
    {
        using var temp = new TempStore();
        var (_, task) = CreateTask(temp.Store);

        var photoSrc = Path.Combine(temp.Folder, "photo.PNG");
        var photoBytes = new byte[] { 137, 80, 78, 71, 1, 2, 3 };
        File.WriteAllBytes(photoSrc, photoBytes);

        var notesSrc = Path.Combine(temp.Folder, "notes.txt");
        File.WriteAllText(notesSrc, "hello attachment");

        var image = temp.Store.AddAttachment(task.Id, photoSrc);
        var doc = temp.Store.AddAttachment(task.Id, notesSrc, "Summary.txt");

        Assert.Equal(task.Id, image.TaskId);
        Assert.Equal("photo.PNG", image.Filename);
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(photoBytes.Length, image.SizeBytes);
        Assert.Matches(@"^[0-9a-f]{32}\.png$", image.StorageKey);

        Assert.Equal("Summary.txt", doc.Filename);
        Assert.Equal("text/plain", doc.MimeType);
        Assert.Matches(@"^[0-9a-f]{32}\.txt$", doc.StorageKey);

        var list = temp.Store.Attachments(task.Id);
        Assert.Equal(2, list.Count);
        Assert.Equal(new[] { image.Id, doc.Id }, list.Select(item => item.Id).ToArray());

        var imagePath = temp.Store.AttachmentPath(image.Id);
        var docPath = temp.Store.AttachmentPath(doc.Id);
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(NoteImages.AttachmentsDir(temp.Path))),
            Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(imagePath)!));
        Assert.Equal(photoBytes, File.ReadAllBytes(imagePath));
        Assert.Equal("hello attachment", File.ReadAllText(docPath));
        Assert.True(NoteImages.IsSafeExistingFile(imagePath));

        Assert.Contains(temp.Store.TaskHistory(task.Id), change => change.Field == "attachments" && change.NewValue == "photo.PNG");

        // Deleting the file on disk leaves AttachmentPath pointing to the expected location so UI can show Missing file.
        File.Delete(docPath);
        Assert.Equal(docPath, temp.Store.AttachmentPath(doc.Id));
        Assert.False(NoteImages.IsSafeExistingFile(docPath));

        temp.Store.RemoveAttachment(doc.Id);
        temp.Store.RemoveAttachment(image.Id);
        Assert.False(File.Exists(imagePath));
        Assert.Empty(temp.Store.Attachments(task.Id));
    }

    [Fact]
    public async Task BackupsKeepAttachedFilesAndAnImportBringsThemBack()
    {
        using var temp = new TempStore();
        var (_, task) = CreateTask(temp.Store);
        var source = Path.Combine(temp.Folder, "spec.txt");
        File.WriteAllText(source, "spec");
        var file = temp.Store.AddAttachment(task.Id, source);
        var copy = Path.Combine(Backups.Folder(temp.Path), "attachments", file.StorageKey);
        var settings = AppSettings.InMemory();
        var model = temp.Model(settings);

        settings.Set(SettingKey.BackUpAttachments, false);
        Assert.True(Backups.BackUp(model));
        Assert.False(File.Exists(copy));
        settings.Set(SettingKey.BackUpAttachments, true);
        string? error = null;
        Assert.True(await Backups.BackUpAsync(temp.Path, settings, message => error = message));
        Assert.Null(error);
        Assert.Equal("spec", File.ReadAllText(copy));

        temp.Store.DeleteTask(task.Id);
        var backup = Directory.GetFiles(Backups.Folder(temp.Path), "*.json").Last();
        Assert.NotNull(model.ImportJson(File.ReadAllText(backup), ImportMode.Merge));
        Assert.Equal(new AttachmentCopies { Copied = 1 }, model.RestoreAttachments(backup));
        Assert.Equal("spec", File.ReadAllText(temp.Store.AttachmentPath(file.Id)));
    }

    [Fact]
    public void AttachmentsRejectInvalidInputsAndInMemoryStore()
    {
        using var memory = ProjectStore.Open(ProjectStore.InMemory);
        var (_, memTask) = CreateTask(memory);
        using var temp = new TempStore();
        var (_, task) = CreateTask(temp.Store);
        var source = Path.Combine(temp.Folder, "sample.txt");
        File.WriteAllText(source, "abc");

        var memError = Assert.Throws<CoreException>(() => memory.AddAttachment(memTask.Id, source));
        Assert.Equal(CoreErrorKind.InvalidInput, memError.Kind);

        var dirError = Assert.Throws<CoreException>(() => temp.Store.AddAttachment(task.Id, temp.Folder));
        Assert.Equal(CoreErrorKind.InvalidInput, dirError.Kind);

        var missingError = Assert.Throws<CoreException>(() => temp.Store.AttachmentPath("missing-id"));
        Assert.Equal(CoreErrorKind.NotFound, missingError.Kind);

        Assert.Throws<CoreException>(() => temp.Store.AddAttachment(task.Id, Path.Combine(temp.Folder, "nope.txt")));
    }

    [Fact]
    public void NoteImagesOnlyPreviewValidCoreBackedLocalImages()
    {
        using var temp = new TempStore();
        var (_, task) = CreateTask(temp.Store);

        var imageSrc = Path.Combine(temp.Folder, "diagram.PNG");
        var imageBytes = new byte[] { 1, 2, 3, 4 };
        File.WriteAllBytes(imageSrc, imageBytes);
        var docSrc = Path.Combine(temp.Folder, "readme.txt");
        File.WriteAllText(docSrc, "not an image");

        var image = temp.Store.AddAttachment(task.Id, imageSrc, "diagram.PNG");
        var doc = temp.Store.AddAttachment(task.Id, docSrc);

        var siblingDir = Path.Combine(temp.Folder, "attachments2");
        Directory.CreateDirectory(siblingDir);
        File.WriteAllBytes(Path.Combine(siblingDir, "evil.png"), [9, 9]);

        var subDir = Path.Combine(NoteImages.AttachmentsDir(temp.Path), "sub");
        Directory.CreateDirectory(subDir);
        File.WriteAllBytes(Path.Combine(subDir, "nested.png"), [8, 8]);

        var snippet = NoteImages.MarkdownSnippet(image.Filename, image.StorageKey);
        Assert.Equal($"![diagram](attachments/{image.StorageKey})", snippet);

        var markdown = string.Join(" ",
            snippet,
            "![Missing](attachments/00000000000000000000000000000000.png)",
            "![Traversal](attachments/../diagram.PNG)",
            "![Sibling](attachments2/evil.png)",
            "![Nested](attachments/sub/nested.png)",
            "![Remote](https://example.com/test.png)",
            "![Http](http://example.com/test.png)",
            "![Data](data:image/png;base64,AAAA)",
            "![File](file:///tmp/diagram.png)",
            $"![Text](attachments/{doc.StorageKey})",
            "![Bad](attachments/bad\0.png)",
            "![Stream](attachments/diagram.png:stream)");

        var found = Assert.Single(NoteImages.ExtractLocalImages(temp.Path, markdown));
        Assert.Equal("diagram", found.Alt);
        Assert.Equal(imageBytes, File.ReadAllBytes(found.FullPath));
        Assert.Equal(temp.Store.AttachmentPath(image.Id), found.FullPath);
        Assert.Empty(NoteImages.ExtractLocalImages(ProjectStore.InMemory, snippet));
    }

    [Fact]
    public void NoteImagesSkipSymlinkTargets()
    {
        using var temp = new TempStore();
        var attachmentsDir = NoteImages.AttachmentsDir(temp.Path);
        Directory.CreateDirectory(attachmentsDir);
        var outside = Path.Combine(temp.Folder, "secret.png");
        File.WriteAllBytes(outside, [1, 2, 3]);
        var linkKey = $"{Guid.NewGuid():N}.png";
        var linkPath = Path.Combine(attachmentsDir, linkKey);

        File.CreateSymbolicLink(linkPath, outside);

        Assert.False(NoteImages.IsSafeExistingFile(linkPath));
        Assert.Empty(NoteImages.ExtractLocalImages(temp.Path, $"![Leak](attachments/{linkKey})"));
    }

    [Fact]
    public void HelpersFormatSizesSanitizeAltTextAndDetectImages()
    {
        Assert.Equal("0 B", NoteImages.FormatFileSize(-5));
        Assert.Equal("0 B", NoteImages.FormatFileSize(0));
        Assert.Equal("512 B", NoteImages.FormatFileSize(512));
        Assert.Equal("1.5 KB", NoteImages.FormatFileSize(1536));
        Assert.Equal("2 MB", NoteImages.FormatFileSize(2 * 1024 * 1024));
        Assert.Equal("1.5 GB", NoteImages.FormatFileSize((long)(1.5 * 1024 * 1024 * 1024)));

        Assert.Equal("![shot (final)](attachments/abc.png)", NoteImages.MarkdownSnippet("shot [final].png", "abc.png"));
        Assert.Equal("pasted-image-20261231-091530.png", NoteImages.PastedImageName(new DateTimeOffset(2026, 12, 31, 9, 15, 30, TimeSpan.FromHours(5.5))));
        var pending = NoteImages.PendingStorageKey("photo.JPG");
        Assert.Matches("^pending-[0-9a-f]{32}\\.JPG$", pending);
        Assert.Equal(pending, NoteImages.PendingStorageKeyFromSource($"attachments/{pending}"));
        Assert.Null(NoteImages.PendingStorageKeyFromSource("attachments/abc.png"));
        Assert.Null(NoteImages.PendingStorageKeyFromSource($"https://example.com/attachments/{pending}"));
        Assert.Equal(
            "Before\n\nAfter",
            NoteImages.RemoveImageByStorageKey($"Before\n![edited alt](attachments/{pending})\nAfter", pending));
        Assert.Equal(
            "Before\n\n![other](attachments/keep.png)\nAfter",
            NoteImages.RemoveImageByStorageKey($"Before\n![edited alt](attachments/{pending})\n![other](attachments/keep.png)\nAfter", pending));
        Assert.True(NoteImages.HasImageByStorageKey($"Before\n![edited alt](attachments/{pending})\nAfter", pending));
        Assert.False(NoteImages.HasImageByStorageKey("Before\nAfter", pending));
        Assert.False(NoteImages.HasImageByStorageKey("![other](attachments/keep.png)", pending));
        Assert.Equal(@"C:\Users\demo\attachments\a.png", NoteImages.NormalizeDisplayPath(@"\\?\C:\Users\demo\attachments\a.png"));
        Assert.Equal(@"\\server\share\a.png", NoteImages.NormalizeDisplayPath(@"\\?\UNC\server\share\a.png"));
        Assert.True(NoteImages.IsPreviewableImage("photo.JPG", "0123456789abcdef0123456789abcdef"));
        Assert.True(NoteImages.IsPreviewableImage("image", "0123456789abcdef0123456789abcdef.webp"));
        Assert.False(NoteImages.IsPreviewableImage("report.pdf", "0123456789abcdef0123456789abcdef.pdf"));
    }

    [Fact]
    public void CreatingTaskWithPendingAttachmentsResolvesMarkdownAndDeletesStagedFiles()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var project = temp.Store.CreateProject("Files");
        var lane = temp.Store.Lanes(project.Id).First(item => item.Status == TaskStatus.Todo);
        model.Reload();

        var staged = Path.Combine(temp.Folder, "staged-shot.png");
        var bytes = new byte[] { 137, 80, 78, 71, 4, 5, 6 };
        File.WriteAllBytes(staged, bytes);
        var key = NoteImages.PendingStorageKey("shot.png");
        var snippet = NoteImages.MarkdownSnippet("shot.png", key);
        var draft = new TaskDraft
        {
            ProjectId = project.Id, LaneId = lane.Id, Title = "New item with pasted image",
            Notes = $"Intro\n{snippet}\nOutro",
        };
        draft.PendingAttachments.Add(new PendingAttachment(key, staged, "shot.png"));

        Assert.True(model.Create(draft));
        Assert.Empty(draft.PendingAttachments);
        Assert.False(File.Exists(staged));

        var task = temp.Store.Tasks(project.Id).Single(item => item.Title == "New item with pasted image");
        var attachment = Assert.Single(temp.Store.Attachments(task.Id));
        Assert.Equal("shot.png", attachment.Filename);
        Assert.Equal(bytes, File.ReadAllBytes(temp.Store.AttachmentPath(attachment.Id)));
        Assert.DoesNotContain(key, task.Notes);
        Assert.Contains($"![shot](attachments/{attachment.StorageKey})", task.Notes);
        Assert.Contains("Intro", task.Notes);
        Assert.Contains("Outro", task.Notes);
    }

    [Fact]
    public void CreatingTaskWithUnreadablePendingAttachmentDropsSnippetAndKeepsTask()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var project = temp.Store.CreateProject("Files");
        var lane = temp.Store.Lanes(project.Id).First(item => item.Status == TaskStatus.Todo);
        model.Reload();

        var key = NoteImages.PendingStorageKey("missing.png");
        var snippet = NoteImages.MarkdownSnippet("missing.png", key);
        var draft = new TaskDraft
        {
            ProjectId = project.Id, LaneId = lane.Id, Title = "New item with missing image",
            Notes = $"Before\n{snippet}\nAfter",
        };
        draft.PendingAttachments.Add(new PendingAttachment(key, Path.Combine(temp.Folder, "missing.png"), "missing.png"));

        Assert.True(model.Create(draft));
        Assert.Empty(draft.PendingAttachments);
        Assert.NotNull(model.ErrorMessage);
        var task = temp.Store.Tasks(project.Id).Single(item => item.Title == "New item with missing image");
        Assert.Empty(temp.Store.Attachments(task.Id));
        Assert.DoesNotContain(key, task.Notes);
        Assert.DoesNotContain("missing.png", task.Notes);
        Assert.Contains("Before", task.Notes);
        Assert.Contains("After", task.Notes);
    }

    [Fact]
    public void CreatingTaskWithUnreadablePendingAttachmentRemovesEditedPlaceholder()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var project = temp.Store.CreateProject("Files");
        var lane = temp.Store.Lanes(project.Id).First(item => item.Status == TaskStatus.Todo);
        model.Reload();

        var key = NoteImages.PendingStorageKey("missing.png");
        var draft = new TaskDraft
        {
            ProjectId = project.Id, LaneId = lane.Id, Title = "New item with edited image alt",
            Notes = $"Before\n![my edited screenshot](attachments/{key})\nAfter",
        };
        draft.PendingAttachments.Add(new PendingAttachment(key, Path.Combine(temp.Folder, "missing.png"), "missing.png"));

        Assert.True(model.Create(draft));
        Assert.Empty(draft.PendingAttachments);
        Assert.NotNull(model.ErrorMessage);
        var task = temp.Store.Tasks(project.Id).Single(item => item.Title == "New item with edited image alt");
        Assert.Empty(temp.Store.Attachments(task.Id));
        Assert.DoesNotContain(key, task.Notes);
        Assert.DoesNotContain("my edited screenshot", task.Notes);
        Assert.Contains("Before", task.Notes);
        Assert.Contains("After", task.Notes);
    }

    [Fact]
    public void DiscardingPendingAttachmentsDeletesStagedFiles()
    {
        using var temp = new TempStore();
        var staged = Path.Combine(temp.Folder, "staged.png");
        File.WriteAllBytes(staged, [1, 2, 3]);
        var draft = new TaskDraft();
        draft.PendingAttachments.Add(new PendingAttachment(NoteImages.PendingStorageKey("shot.png"), staged, "shot.png"));

        draft.DiscardPendingAttachments();

        Assert.Empty(draft.PendingAttachments);
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public void TaskDraftCopyWithSharedPendingAttachmentsKeepsStagedFilesUntilCleared()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var staged = Path.Combine(temp.Folder, "staged.png");
        File.WriteAllBytes(staged, [1, 2, 3]);
        var key = NoteImages.PendingStorageKey("shot.png");
        var draft = new TaskDraft { Title = "New item" };
        draft.PendingAttachments.Add(new PendingAttachment(key, staged, "shot.png"));
        model.TaskDraft = draft;

        var copy = draft with { Title = "Edited title" };
        model.TaskDraft = copy;

        Assert.Same(copy, model.TaskDraft);
        Assert.Equal(key, Assert.Single(copy.PendingAttachments).StorageKey);
        Assert.True(File.Exists(staged));

        model.TaskDraft = null;

        Assert.Null(model.TaskDraft);
        Assert.Empty(copy.PendingAttachments);
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public void ReplacingTaskDraftDeletesStagedFiles()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var staged = Path.Combine(temp.Folder, "staged.png");
        File.WriteAllBytes(staged, [1, 2, 3]);
        var draft = new TaskDraft { Title = "New item" };
        draft.PendingAttachments.Add(new PendingAttachment(NoteImages.PendingStorageKey("shot.png"), staged, "shot.png"));
        model.TaskDraft = draft;

        var replacement = new TaskDraft { Title = "Another item" };
        model.TaskDraft = replacement;

        Assert.Same(replacement, model.TaskDraft);
        Assert.Empty(draft.PendingAttachments);
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public void CreatingTaskSkipsPendingAttachmentRemovedFromNotes()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var project = temp.Store.CreateProject("Files");
        var lane = temp.Store.Lanes(project.Id).First(item => item.Status == TaskStatus.Todo);
        model.Reload();

        var staged = Path.Combine(temp.Folder, "staged-removed.png");
        File.WriteAllBytes(staged, [137, 80, 78, 71, 4, 5, 6]);
        var key = NoteImages.PendingStorageKey("shot.png");
        var notesWithImage = $"Intro\n{NoteImages.MarkdownSnippet("shot.png", key)}\nOutro";
        var draft = new TaskDraft
        {
            ProjectId = project.Id, LaneId = lane.Id, Title = "New item without the pasted image",
            Notes = NoteImages.RemoveImageByStorageKey(notesWithImage, key),
        };
        draft.PendingAttachments.Add(new PendingAttachment(key, staged, "shot.png"));

        Assert.True(model.Create(draft));

        Assert.Empty(draft.PendingAttachments);
        Assert.False(File.Exists(staged));
        var task = temp.Store.Tasks(project.Id).Single(item => item.Title == "New item without the pasted image");
        Assert.Empty(temp.Store.Attachments(task.Id));
        Assert.Equal("Intro\n\nOutro", task.Notes);
        Assert.DoesNotContain(key, task.Notes);
    }

    [Fact]
    public void CreatingTaskKeepsPendingAttachmentWhoseAltTextWasEdited()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var project = temp.Store.CreateProject("Files");
        var lane = temp.Store.Lanes(project.Id).First(item => item.Status == TaskStatus.Todo);
        model.Reload();

        var staged = Path.Combine(temp.Folder, "staged-edited.png");
        var bytes = new byte[] { 137, 80, 78, 71, 7, 8, 9 };
        File.WriteAllBytes(staged, bytes);
        var key = NoteImages.PendingStorageKey("shot.png");
        var draft = new TaskDraft
        {
            ProjectId = project.Id, LaneId = lane.Id, Title = "New item with edited alt text",
            Notes = $"Before\n![my edited screenshot](attachments/{key})\nAfter",
        };
        draft.PendingAttachments.Add(new PendingAttachment(key, staged, "shot.png"));

        Assert.True(model.Create(draft));

        var task = temp.Store.Tasks(project.Id).Single(item => item.Title == "New item with edited alt text");
        var attachment = Assert.Single(temp.Store.Attachments(task.Id));
        Assert.Equal(bytes, File.ReadAllBytes(temp.Store.AttachmentPath(attachment.Id)));
        Assert.Contains($"![my edited screenshot](attachments/{attachment.StorageKey})", task.Notes);
        Assert.DoesNotContain(key, task.Notes);
        Assert.False(File.Exists(staged));
    }

    [Fact]
    public async Task StagingPendingAttachmentCopiesFileAndDiscardDeletesIt()
    {
        using var temp = new TempStore();
        var source = Path.Combine(temp.Folder, "photo.png");
        var bytes = new byte[] { 137, 80, 78, 71, 10, 11, 12 };
        File.WriteAllBytes(source, bytes);
        var pending = new PendingAttachmentCollection();

        var markup = await pending.StageAsync(source, "photo.png");

        var staged = Assert.Single(pending);
        Assert.Equal(NoteImages.MarkdownSnippet("photo.png", staged.StorageKey), markup);
        Assert.NotEqual(Path.GetFullPath(source), Path.GetFullPath(staged.SourcePath));
        Assert.Equal(bytes, File.ReadAllBytes(staged.SourcePath));

        pending.Discard();

        Assert.Empty(pending);
        Assert.False(File.Exists(staged.SourcePath));
        Assert.Null(await pending.StageAsync(source, "again.png"));
    }

    [Fact]
    public async Task DiscardDuringStagingDeletesTemporaryFileWhenCopyFinishes()
    {
        var pending = new PendingAttachmentCollection();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? copied = null;
        var stage = pending.StageAsync("source.png", "shot.png", default, async (_, destination, _) =>
        {
            copied = destination;
            await File.WriteAllBytesAsync(destination, [1, 2, 3]);
            started.TrySetResult(true);
            await release.Task;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(File.Exists(copied));

        pending.Discard();
        release.TrySetResult(true);

        Assert.Null(await stage);
        Assert.Empty(pending);
        Assert.False(File.Exists(copied));
    }

    [Fact]
    public async Task CancelledStagingDeletesTemporaryFileWhenCopyFinishes()
    {
        var pending = new PendingAttachmentCollection();
        using var cancel = new CancellationTokenSource();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? copied = null;
        var stage = pending.StageAsync("source.png", "shot.png", cancel.Token, async (_, destination, _) =>
        {
            copied = destination;
            await File.WriteAllBytesAsync(destination, [1, 2, 3]);
            started.TrySetResult(true);
            await release.Task;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancel.Cancel();
        release.TrySetResult(true);

        Assert.Null(await stage);
        Assert.Empty(pending);
        Assert.False(File.Exists(copied));
    }

    [Fact]
    public async Task InvalidatingAttachmentContextCancelsPasteAndDeletesTemporaryFile()
    {
        var context = new AttachmentContext();
        var (version, token) = context.Capture();
        var pending = new PendingAttachmentCollection();
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? copied = null;
        var stage = pending.StageAsync("source.png", "shot.png", token, async (_, destination, _) =>
        {
            copied = destination;
            await File.WriteAllBytesAsync(destination, [4, 5, 6]);
            started.TrySetResult(true);
            await release.Task;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        context.Invalidate();
        Assert.False(context.IsCurrent(version));
        Assert.True(token.IsCancellationRequested);
        release.TrySetResult(true);

        Assert.Null(await stage);
        Assert.Empty(pending);
        Assert.False(File.Exists(copied));
        var (nextVersion, nextToken) = context.Capture();
        Assert.True(context.IsCurrent(nextVersion));
        Assert.False(nextToken.IsCancellationRequested);
    }

    [Fact]
    public async Task AwaitingPendingStageBeforeCreateKeepsImage()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var project = temp.Store.CreateProject("Files");
        var lane = temp.Store.Lanes(project.Id).First(item => item.Status == TaskStatus.Todo);
        model.Reload();

        var source = Path.Combine(temp.Folder, "clipboard.png");
        var bytes = new byte[] { 137, 80, 78, 71, 13, 14, 15 };
        File.WriteAllBytes(source, bytes);
        var draft = new TaskDraft { ProjectId = project.Id, LaneId = lane.Id, Title = "New item pasted before Create" };
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stage = draft.PendingAttachments.StageAsync(source, "pasted.png", default, async (_, destination, _) =>
        {
            await File.WriteAllBytesAsync(destination, bytes);
            started.TrySetResult(true);
            await release.Task;
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var idle = draft.PendingAttachments.WaitForIdleAsync();
        Assert.False(idle.IsCompleted);

        release.TrySetResult(true);
        await idle;
        var markup = await stage;
        Assert.NotNull(markup);
        draft.Notes = $"Intro\n{markup}";

        Assert.True(model.Create(draft));

        var task = temp.Store.Tasks(project.Id).Single(item => item.Title == "New item pasted before Create");
        var attachment = Assert.Single(temp.Store.Attachments(task.Id));
        Assert.Equal(bytes, File.ReadAllBytes(temp.Store.AttachmentPath(attachment.Id)));
        Assert.Contains($"![pasted](attachments/{attachment.StorageKey})", task.Notes);
        Assert.Empty(draft.PendingAttachments);
    }

    [Fact]
    public void AppModelAttachmentHelpersRoundTripAndFireReloaded()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var (_, task) = CreateTask(temp.Store);
        model.Reload();

        var reloadedCount = 0;
        model.Reloaded += () => reloadedCount++;

        var good = Path.Combine(temp.Folder, "spec.txt");
        File.WriteAllText(good, "spec");
        var added = model.AddAttachment(task.Id, good);
        Assert.NotNull(added);
        Assert.Equal(1, reloadedCount);
        Assert.Single(model.AttachmentsFor(task.Id));
        Assert.True(File.Exists(model.AttachmentPath(added.Id)));

        var second = Path.Combine(temp.Folder, "extra.txt");
        File.WriteAllText(second, "extra");
        var batchCount = model.AddAttachments(task.Id, new (string, string?)[] { (second, "renamed.txt"), (temp.Folder, "folder") });
        Assert.Equal(1, batchCount);
        Assert.Equal(2, reloadedCount);
        Assert.Equal(2, model.AttachmentsFor(task.Id).Count);
        Assert.Contains("folder", model.ErrorMessage ?? "");

        Assert.True(model.RemoveAttachment(added));
        Assert.Equal(3, reloadedCount);
        Assert.Single(model.AttachmentsFor(task.Id));
    }

    [Fact]
    public void RemovingAttachmentRemovesItsNoteImageReferenceAndKeepsOtherAttachments()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var (project, task) = CreateTask(temp.Store);
        model.Reload();

        var firstSrc = Path.Combine(temp.Folder, "first.png");
        File.WriteAllBytes(firstSrc, [137, 80, 78, 71, 1, 2, 3]);
        var secondSrc = Path.Combine(temp.Folder, "second.jpg");
        File.WriteAllBytes(secondSrc, [255, 216, 255, 224, 4, 5, 6]);

        var first = model.AddAttachment(task.Id, firstSrc, "first.png")!;
        var second = model.AddAttachment(task.Id, secondSrc, "second.jpg")!;
        var current = model.Tasks.Single(item => item.Id == task.Id);
        var firstSnippet = NoteImages.MarkdownSnippet(first.Filename, first.StorageKey);
        var secondSnippet = NoteImages.MarkdownSnippet(second.Filename, second.StorageKey);
        var notes = $"Intro\n{firstSnippet}\nMiddle\n{secondSnippet}\nOutro";
        model.Save(current with { Notes = notes }, current);
        Assert.Equal(notes, model.Tasks.Single(item => item.Id == task.Id).Notes);

        var firstPath = model.AttachmentPath(first.Id)!;
        Assert.True(model.RemoveAttachment(first));

        Assert.False(File.Exists(firstPath));
        Assert.Equal(new[] { second.Id }, model.AttachmentsFor(task.Id).Select(item => item.Id).ToArray());
        var saved = temp.Store.Tasks(project.Id).Single(item => item.Id == task.Id);
        Assert.Equal($"Intro\n\nMiddle\n{secondSnippet}\nOutro", saved.Notes);
        Assert.DoesNotContain(first.StorageKey, saved.Notes);
        Assert.Equal(saved.Notes, model.Tasks.Single(item => item.Id == task.Id).Notes);
    }

    [Fact]
    public void RemovingUnreferencedAttachmentLeavesNotesAlone()
    {
        using var temp = new TempStore();
        var model = temp.Model();
        var (project, task) = CreateTask(temp.Store);
        model.Reload();

        var src = Path.Combine(temp.Folder, "spec.txt");
        File.WriteAllText(src, "spec");
        var added = model.AddAttachment(task.Id, src, "spec.txt")!;
        var current = model.Tasks.Single(item => item.Id == task.Id);
        model.Save(current with { Notes = "No image here" }, current);
        Assert.Equal("No image here", model.Tasks.Single(item => item.Id == task.Id).Notes);

        Assert.True(model.RemoveAttachment(added));

        var saved = temp.Store.Tasks(project.Id).Single(item => item.Id == task.Id);
        Assert.Equal("No image here", saved.Notes);
        Assert.Equal("No image here", model.Tasks.Single(item => item.Id == task.Id).Notes);
        Assert.Empty(model.AttachmentsFor(task.Id));
    }
}

