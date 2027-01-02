using System.Collections;

namespace OpenBoard.Core;

/// <summary>
/// The images staged for a new work item, shared by copies of its draft. Staging copies a pasted or
/// picked file to a temporary path; discarding deletes every staged file, cancels in-flight copies,
/// and makes them clean up their temporary file when they finish.
/// </summary>
public sealed class PendingAttachmentCollection : IReadOnlyList<PendingAttachment>
{
    /// <summary>Matches MAX_ATTACHMENT_BYTES in core/src/model.rs; checked before staging a copy.</summary>
    public const long MaxAttachmentBytes = 100L * 1024 * 1024;

    private readonly object gate = new();
    private readonly List<PendingAttachment> items = new();
    private readonly List<TaskCompletionSource<bool>> active = new();
    private readonly CancellationTokenSource discard = new();
    private bool closed;

    public int Count
    {
        get { lock (gate) return items.Count; }
    }

    public PendingAttachment this[int index]
    {
        get { lock (gate) return items[index]; }
    }

    public void Add(PendingAttachment item)
    {
        lock (gate)
        {
            if (!closed) items.Add(item);
        }
    }

    public void Clear()
    {
        lock (gate) items.Clear();
    }

    public IEnumerator<PendingAttachment> GetEnumerator()
    {
        PendingAttachment[] snapshot;
        lock (gate) snapshot = items.ToArray();
        return ((IEnumerable<PendingAttachment>)snapshot).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>
    /// Copies a pasted or picked image into a temporary file and stages it in the draft. Returns the
    /// markdown snippet for it, or null when the copy failed or the draft was discarded meanwhile.
    /// </summary>
    public async Task<string?> StageAsync(
        string sourcePath,
        string fileName,
        CancellationToken cancellationToken = default,
        Func<string, string, CancellationToken, Task>? copy = null)
    {
        var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken discardToken;
        lock (gate)
        {
            if (closed) return null;
            discardToken = discard.Token;
            active.Add(signal);
        }
        try
        {
            return await StageCoreAsync(sourcePath, fileName, cancellationToken, discardToken, copy);
        }
        finally
        {
            lock (gate) active.Remove(signal);
            signal.TrySetResult(true);
        }
    }

    /// <summary>Waits for the in-flight staging copies to settle.</summary>
    public async Task WaitForIdleAsync()
    {
        while (true)
        {
            Task[] pending;
            lock (gate) pending = active.Select(item => item.Task).ToArray();
            if (pending.Length == 0) return;
            await Task.WhenAll(pending);
        }
    }

    /// <summary>Deletes every staged file, cancels in-flight copies, and refuses further staging.</summary>
    public void Discard()
    {
        PendingAttachment[] removed;
        lock (gate)
        {
            if (closed) return;
            closed = true;
            removed = items.ToArray();
            items.Clear();
        }
        try { discard.Cancel(); }
        catch (ObjectDisposedException) { }
        foreach (var pending in removed) pending.DeleteSource();
    }

    private async Task<string?> StageCoreAsync(
        string sourcePath,
        string fileName,
        CancellationToken cancellationToken,
        CancellationToken discardToken,
        Func<string, string, CancellationToken, Task>? copy)
    {
        var key = NoteImages.PendingStorageKey(fileName);
        var temp = Path.Combine(Path.GetTempPath(), $"openboard-pending-{Guid.NewGuid():N}{Path.GetExtension(fileName)}");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, discardToken);
        var token = linked.Token;
        try
        {
            if (File.Exists(sourcePath) && new FileInfo(sourcePath).Length > MaxAttachmentBytes) return null;
            if (copy is not null) await copy(sourcePath, temp, token);
            else await CopyFileAsync(sourcePath, temp, token);
            lock (gate)
            {
                if (closed || token.IsCancellationRequested) return null;
                items.Add(new PendingAttachment(key, temp, fileName));
                return NoteImages.MarkdownSnippet(fileName, key);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            // A copy that lost its race with Discard must not leave its temporary file behind.
            var kept = false;
            lock (gate) kept = !closed && items.Any(item => item.SourcePath == temp);
            if (!kept) DeleteFile(temp);
        }
    }

    private static async Task CopyFileAsync(string sourcePath, string temp, CancellationToken token)
    {
        await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await input.CopyToAsync(output, token);
    }

    private static void DeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
